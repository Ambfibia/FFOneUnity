using System;
using System.Linq;
using FFOne.Content;
using FFOne.Integration;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    /// <summary>Gameplay view lifetime, source pivot placement, navigation and data binding.</summary>
    public sealed partial class GameplayUiController : IDisposable
    {
        readonly VisualElement parent;
        readonly UiLayers layers;
        readonly GameplayUiSession session;
        readonly Action settings, quit, toggleFullscreen;
        GameplayNanoComView.Slide nanoComSlide;
        readonly Action<string> playSound;
        GameplayWindow? previousWindow;
        readonly GameplayMinimap minimap;
        internal float MinimapBottom => minimap.Bottom;
        readonly GameplayRewardCounters rewardCounters;
        Image mailAlarm;
        FFOne.Network.CharacterInfo previewCharacter;
        PreviewStage appearancePreview;
        float mailAlarmUntil, minimapRatio = GameplayMinimap.DefaultRatio;
        readonly GameplayDistrictHud districtHud;
        string objectiveLanguage;
        int objectiveMissionId, objectiveNpcType;
        bool objectiveWaypoint;
        object objectiveQuests, objectiveInventory;
        string trackedProgress;
        int? trackedSeconds;
        GameplayQuestState trackedQuest;
        internal FFOne.World.WorldMissionDefinition TrackedTask => trackedQuest == null
            ? null : FFOne.World.WorldMissionCatalog.Load().Find(trackedQuest.TaskId);
        GameplayMissionPresentation trackedObjective;
        float cameraHeading;
        readonly EventCallback<GeometryChangedEvent> geometry;
        readonly StyleSheet gameplayStyle;
        string language;
        string T(string key) => LocalizationCatalog.Lookup(key, language);
        bool disposed, interactionSuspended;
        GameplayUiState boundState = GameplayUiState.Empty;
        int lastWindowChangeFrame = -1;
        internal bool WindowChangedThisFrame => lastWindowChangeFrame == Time.frameCount;
        internal bool EditingText
        {
            get
            {
                var focus = parent.panel?.focusController.focusedElement as VisualElement;
                return focus is TextField || focus?.GetFirstAncestorOfType<TextField>() != null;
            }
        }
        Button menuLeave, menuVehicle, menuWarp, menuMap, menuCancelRace, menuTimeLab, menuCamera, menuPhoto, menuAdmin;
        Label menuVehicleCaption, menuWarpCaption;
        public GameplayHudController Hud { get; }
        public GameplayNanoHudController NanoHud { get; }
        public GameplayWindowHost Windows { get; }
        public event Action InputGateChanged;
        public event Action<Image> InventoryAvatarChanged;
        internal bool AllowsMenuAutoRun => !EditingTranslation && !selectingTranslation &&
            Windows.Current is GameplayWindow.NanoCom or GameplayWindow.Admin && prompt == null &&
            gameGuide == null && !mentorDeparture && !expandedInvitation;
        public bool InputBlocked => selectingTranslation || WorldHudBlocked || ApplyingNanoPreset;
        internal bool WorldHudBlocked => Windows.IsOpen || OverlayBlocksInput;
        bool OverlayBlocksInput => EditingTranslation || rewardPreview || prompt != null || gameGuide != null || mentorDeparture ||
            AwaitingTransport || expandedInvitation;
        internal bool UsesComputer => IsComputerWindow(Windows.Current);
        internal bool UsesInventoryLoop => Windows.Current is GameplayWindow.Inventory or GameplayWindow.Nanos
            or GameplayWindow.Service or GameplayWindow.Trade or GameplayWindow.Mail ||
            Windows.Current == GameplayWindow.Travel && crocView;

        // GameFrame.CreateGameMode treats the HUD shortcut menu separately from full-screen modes.
        internal static bool IsComputerWindow(GameplayWindow? window) => window is GameplayWindow.Inventory
            or GameplayWindow.Nanos or GameplayWindow.Journal or GameplayWindow.Service or GameplayWindow.Trade
            or GameplayWindow.Map or GameplayWindow.Mail or GameplayWindow.Mentor or GameplayWindow.Barber or GameplayWindow.Admin;
        bool allowGroupInvites=true;
        bool showNpcMessagesInChat = true;

        public GameplayUiController(VisualElement parent, GameplayUiSession session, string language, Action settings, Action quit, Action<string> playSound = null, Action toggleFullscreen = null)
        {
            this.parent = parent; this.session = session; this.language = language; this.settings = settings; this.quit = quit;
            this.playSound = playSound;
            this.toggleFullscreen = toggleFullscreen;
            layers = UiLayers.For(parent);
            gameplayStyle = ContentAssets.Load<StyleSheet>("ui/styles/Gameplay");
            if (gameplayStyle) parent.styleSheets.Add(gameplayStyle);
            Hud = new GameplayHudController(layers.Host(UiLayer.Hud), language);
            rewardCounters = new GameplayRewardCounters(Hud.View, layers.Host(UiLayer.Notification), language, playSound);
            NanoHud = new GameplayNanoHudController(layers.Host(UiLayer.Hud));
            hudStatus = new GameplayHudStatus(Hud.View, layers.Host(UiLayer.CombatFrame), "hud", language);
            hudStatus.AttachToStatus(Hud.StatusCard);
            targetHud = new GameplayTargetHud(Hud.View, "hud");
            Hud.View.RegisterCallback<GeometryChangedEvent>(_ => {
                targetHud.Layout();
                hudStatus.Layout(Hud.View.resolvedStyle.width, Hud.View.resolvedStyle.height);
            });
            minimap = new GameplayMinimap(Hud.View, "hud", "");
            districtHud = new GameplayDistrictHud(Hud.View, minimap);
            mailAlarm = FFWidgets.Image(minimap.View, "hud-new-mail", GameplayMinimap.Art + "new-mail", 145.5f, 158, 19, 14);
            mailAlarm.style.display = DisplayStyle.None;
            Windows = new GameplayWindowHost(layers.Host(UiLayer.Window),
                window => window switch
                {
                    GameplayWindow.Map => CurrentMapZone() != RetrobutionMapLayout.Unavailable,
                    GameplayWindow.Admin => AdminAvailable,
                    _ => true
                });
            chatView = FFView.InstantiateClass("ui/views/Retrobution/Chat", "ff-chat-root");
            BindChat(chatView); layers.Add(chatView, UiLayer.Hud);
            Windows.Register(GameplayWindow.NanoCom, GetNanoCom);
            Register(GameplayWindow.Journal, "MissionJournal", "ff-journal-root", BindJournal);
            Register(GameplayWindow.Inventory, "Inventory", "inventory-screen", BindInventory);
            Register(GameplayWindow.Nanos, "Inventory", "inventory-screen", BindNanoWindow);
            Register(GameplayWindow.Trade, "Trade", "ff-trade-root", BindTrade);
            Register(GameplayWindow.Admin, "AdminMenu", "ff-admin-root", BindAdmin);
            Register(GameplayWindow.Map, "WorldMap", "ff-world-map", BindMap);
            Windows.Register(GameplayWindow.Service, BuildServiceView);
            Windows.Register(GameplayWindow.Contacts, BuildSocialView);
            Windows.Register(GameplayWindow.Mail, BuildMailView);
            Windows.Register(GameplayWindow.Travel, BuildTravelView);
            Windows.Register(GameplayWindow.Mentor, BuildMentorView);
            Windows.Register(GameplayWindow.CashMall, BuildCashMall);
            Windows.Register(GameplayWindow.Race, BuildRaceWindow);
            Windows.Register(GameplayWindow.NpcServices, BuildNpcServices);
            Windows.Register(GameplayWindow.Barber, BuildBarber);
            Windows.Register(GameplayWindow.NpcMissions, BuildNpcMissionMenu);
            Windows.Changed += WindowChanged;
            session.Vehicle.Resolved += VehicleResolved;
            session.ContentChanged += Bind;
            session.Inventory.Resolved += OnInventoryResult;
            session.Inventory.Combined += ReceiveCroc;
            session.MissionEdge += OnNpcMissionEdge;
            session.AutomaticMissionSelection += TrackSelectedMission;
            session.ServerError += OnMissionError;
            session.RewardReceived += rewardCounters.Receive;
            session.RewardReceived += CheckRewardHints;
            session.QuestLootReceived += rewardCounters.QueueQuestLoot;
            session.RewardReceived += ShowRewardChat;
            geometry = _ => RefreshViewport();
            parent.RegisterCallback(geometry);
            parent.RegisterCallback<KeyDownEvent>(OnInvitationKey, TrickleDown.TrickleDown);
            // The persistent frontend root can have its final size before this HUD exists.
            Hud.View.RegisterCallback<GeometryChangedEvent>(_ => PlaceMinimap());
            PlaceMinimap();
            PlaceChat();
            chatView.RegisterCallback<GeometryChangedEvent>(_ => PlaceChat());
            SetChatActive(false);
            Bind(session.Snapshot);
        }

        internal void RefreshViewport()
        {
            Hud.Layout(); NanoHud.Layout();
            targetHud.Layout();
            hudStatus.Layout(parent.resolvedStyle.width, parent.resolvedStyle.height);
            PlaceMinimap(); PlaceWindow(); PlaceChat(); launcherHud?.Layout();
        }

        void Register(GameplayWindow id, string asset, string role, Action<VisualElement> bind)
        {
            Windows.Register(id, () => {
                string address = "ui/views/Retrobution/" + asset;
                var root = FFView.InstantiateClass(address, role);
                bind(root);
                root.Query<ScrollView>().ForEach(scroll => scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden);
                root.RegisterCallback<GeometryChangedEvent>(_ => PlaceWindow());
                return root;
            });
        }

        internal void ConfigureAppearancePreview(FFOne.Network.CharacterInfo character, PreviewStage preview, Action committed)
        {
            previewCharacter = character;
            appearancePreview = preview;
            barberCommitted = committed;
        }

        void WindowChanged()
        {
            afterDismount = null;
            if (Windows.Current != GameplayWindow.Trade) tradeChatList = null;
            if (Windows.Current != GameplayWindow.Mail) mailDraft = null;
            else if (guideMailNotice.Visible) DismissGuideMailNotice();
            if (Windows.Current != GameplayWindow.Nanos) stationNpcId = null;
            if (Windows.Current != GameplayWindow.Contacts) selectedPeer = null;
            if (previousWindow == GameplayWindow.Barber && Windows.Current != GameplayWindow.Barber && appearancePreview)
                appearancePreview.EndDraft();
            UpdateNpcConversation();
            if (gameGuide != null) CloseGuide(false);
            if (!disposed && session.Snapshot.IsActive && previousWindow != Windows.Current)
            {
                if (HasWindowSound(previousWindow) || previousWindow == GameplayWindow.Travel)
                    playSound?.Invoke("close_screen");
                if (HasWindowSound(Windows.Current))
                    playSound?.Invoke("open_screen");
            }
            if (Windows.Current != previousWindow)
            {
                int tip = Windows.Current switch {
                    GameplayWindow.Inventory => 3, GameplayWindow.Nanos => 39,
                    GameplayWindow.Mail => 11, GameplayWindow.Trade => 34, _ => 0
                };
                if (tip > 0) CheckFirstUse(tip);
            }
            nanoComSlide?.Cancel();
            if (previousWindow == GameplayWindow.NanoCom && !Windows.IsOpen && !DetachedCameraActive)
                nanoComSlide?.Close(minimap.View);
            previousWindow = Windows.Current;
            var hud = layers.Host(UiLayer.Hud);
            hud.EnableInClassList("ff-hud--journal", Windows.Current == GameplayWindow.Journal);
            hud.EnableInClassList("ff-hud--conversation", ConversationNpcId.HasValue);
            ServiceWindowChanged();
            lastWindowChangeFrame = Time.frameCount;
            CancelItemDrag();
            RefreshMissionNotificationVisibility();
            foreach (var slot in itemSlots.Keys.Where(slot => Windows.View == null || !Windows.View.Contains(slot)).ToArray()) itemSlots.Remove(slot);
            if (Windows.Current != GameplayWindow.Admin) menuCamera = null;
            if (Windows.Current == GameplayWindow.NanoCom)
            {
                GameplayNanoComView.AttachMinimap(Windows.View, minimap.View);
                nanoComSlide.Open();
                menuAdmin.parent.EnableInClassList("nanocom-shortcuts--admin", AdminAvailable);
                menuAdmin.SetEnabled(AdminAvailable);
                RefreshRouteShortcut();
                menuPhoto.parent.EnableInClassList("nanocom-shortcuts--photo", cameraWorld && !session.Snapshot.IsTutorial);
                RefreshShortcuts();
                RefreshVehicle();
            }
            else
            {
                Hud.View.Add(minimap.View);
                PlaceMinimap();
            }
            PlaceWindow();
            UpdateMinimap();
            SetChatActive(Windows.Current == GameplayWindow.NanoCom);
            RefreshWindowInput();
            if (Windows.Current == GameplayWindow.Mail) RefreshMail();
            if (Windows.Current == GameplayWindow.Journal) RefreshJournal();
            else
            {
                if (missionDialog || missionNpc != null) selectedMissionTask = 0;
                missionDialog = false;
                missionNpc = null;
            }
            if (Windows.Current != GameplayWindow.NpcMissions) missionMenuNpc = null;
            InventoryAvatarChanged?.Invoke(Windows.Current == GameplayWindow.Trade ? null : Windows.View?.Q<Image>(className: "inventory-avatar"));
            InputGateChanged?.Invoke();
        }

        public void SetLanguage(string value)
        {
            if (language == value) return;
            CloseTranslation();
            if (translations != null) translations.Language = value;
            if (translationDialog != null)
            {
                translationView = FFView.InstantiateClass("ui/views/Retrobution/AdminMenu", "ff-l10n-dialog");
                translationDialog = null;
            }
            language = value;
            if (nanoComSlide != null && Windows.Current != GameplayWindow.NanoCom)
            {
                nanoComSlide.Cancel();
                LocalizeNanoCom(nanoComSlide.Root);
            }
            Hud.SetLanguage(language);
            rewardCounters.SetLanguage(language);
            hudStatus.SetLanguage(language);
            BindActiveNano(session.Snapshot);
            hudStatus.Layout(Hud.View.resolvedStyle.width, Hud.View.resolvedStyle.height);
            UpdateMinimap();
            LocalizeChat();
            RefreshChat(chatView);
            launcherHud?.SetLanguage(language);
            LocalizeBuddy();
            if (socialClient != null) guideMails = BuildGuideMail();
            if (ServiceActive) { _ = CloseService(); return; }
            bool restoreNanoCard = StationCardOpen;
            Windows.Refresh();
            if (restoreNanoCard && StationRoot != null) ShowNanoCard(StationRoot, selectedStationNano);
        }

        bool technicalMissionSounds;

        internal void ApplyDisplayPreferences(JObject preferences)
        {
            ApplyConversationCamera();
            minimap.SetClockEnabled((bool?)preferences?["display"]?["nanocom_clock"] ?? true);
            ApplyChatPreferences(preferences);
            technicalMissionSounds = (bool?)preferences?["display"]?["technical_mission_sounds"] ?? false;
            showNpcMessagesInChat = (bool?)preferences?["display"]?["npc_messages_in_chat"] ?? true;
            journalNotice.NewTextOnly = (bool?)preferences?["display"]?["journal_new_text_only"] ?? true;
            firstUseHintsEnabled = (bool?)preferences?["display"]?["game_hint"] ?? true;
            ApplyWorldDisplayPreferences(preferences);
        }

        public void Tick(float delta, JObject preferences, bool externalModal)
        {
            if (translations != null && !CanEditTranslations) DisposeTranslations();
            if (DetachedCameraActive && (externalModal || InputBlocked)) cameraWorld.ExitDetachedCamera();
            if (editTranslations && !DetachedCameraActive) UpdateTranslationSelection();
            TickNanoStation(Time.unscaledTime);
            if (TranslationConsumesInput) return;
            SetInteractionSuspended(externalModal);
            TickNanoReward();
            TickFirstUse(delta);
            TickMissionCalls();
            TickMissionNotices(delta);
            Hud.Tick(delta);
            TickHudVisibility(delta, objectiveMarker, conversationNpc != null || missionDialog || missionDialogue != null);
            districtHud.Tick(delta);
            TickAchievements(delta);
            // Reward notifications live above the HUD, which hides itself during conversations.
            bool showRewards = Windows.Current != GameplayWindow.NanoCom &&
                !rewardPreview && !interactionSuspended;
            rewardCounters.Tick(delta, showRewards, !InputBlocked && !externalModal);
            TickMissionClock();
            TickInventory();
            TickServices();
            TickSocial();
            allowBuddyInvites=(bool?)preferences?["social"]?["buddy"]??true;
            allowGroupInvites=(bool?)preferences?["social"]?["group"]??true;
            allowTradeInvites = (bool?)preferences?["social"]?["trade"] ?? true;
            TickInvitations();
            TickTravel();
            RefreshShortcuts();
            TickBarber();
            TickRace();
            TickVehicle();
            // The motor owns aiming and cancellation. Keep timers running without opening a window.
            if (DetachedCameraActive || launcherHud != null || CrocInProgress || AwaitingTransport) return;
            if (Windows.Current == GameplayWindow.Race && raceScreen == RaceScreen.Result) return;
            if (Windows.Current == GameplayWindow.Barber || rewardPreview || expandedInvitation || gameGuide != null || buddyEntry != null || Windows.Current == GameplayWindow.Mentor || externalModal || disposed || Time.frameCount == lastWindowChangeFrame || !session.Snapshot.IsActive || prompt != null || TradeWindowActive || ServiceActive) return;
            bool editingText = EditingText;
            if (journalNotice.DismissPressed(editingText)) return;
            if (GameplayInput.PressedOnGamepad(GameplayAction.Menu))
            {
                Windows.Toggle(GameplayWindow.NanoCom);
                return;
            }
            if (editingText) return;
            // While a window owns navigation, its buttons must not also open another window.
            bool Shortcut(GameplayAction action) => Windows.IsOpen
                ? GameplayInput.WindowShortcut(action) : GameplayInput.Pressed(action);
            if (!Windows.IsOpen && minimap.UpdateClockInput()) playSound?.Invoke("tab_click01");
            if (GameplayInput.Pressed(GameplayAction.PhotoMode) && (!Windows.IsOpen || Windows.Current == GameplayWindow.NanoCom))
                EnterDetachedCamera(true);
            else if (Shortcut(GameplayAction.Menu))
            {
                if (worldWelcome != null && CanShowWorldWelcome) DismissWorldWelcome();
                else Windows.Toggle(GameplayWindow.NanoCom);
            }
            else if (Shortcut(GameplayAction.Inventory)) Windows.Toggle(GameplayWindow.Inventory);
            else if (Shortcut(GameplayAction.CycleMission) && !InputBlocked) TrackJournalMission(session.NextJournalMission());
            else if (Shortcut(GameplayAction.Journal)) Windows.Toggle(GameplayWindow.Journal);
            else if (Shortcut(GameplayAction.Email))
            {
                if (Windows.Current == GameplayWindow.Mail) CloseWindow();
                else OpenMail();
            }
            else if (Shortcut(GameplayAction.WorldMap)) Windows.Toggle(GameplayWindow.Map);
            else if (Shortcut(GameplayAction.NanoBook)) Windows.Toggle(GameplayWindow.Nanos);
        }

        internal void UnignorePlayer(int slot)
        {
            // Settings is an external modal. The normal social gate would block its own action.
            if (socialClient == null || disposed || !session.Snapshot.IsActive) return;
            var friends = social.Friends;
            if (slot < 0 || slot >= friends.Count || friends[slot]?.Blocked != true) return;
            var friend = friends[slot];
            _ = SocialSend(() => socialClient.RemoveFriendAsync(friend.Slot, friend.Uid, false, socialToken));
        }

        void RefreshWindowInput()
        {
            Windows.View?.SetEnabled(!interactionSuspended && gameGuide == null && !(ApplyingNanoPreset && StationRoot != null));
            if (Windows.View?.userData is InventorySlots slots) slots.RefreshUseAction?.Invoke();
        }

        public void SetInteractionSuspended(bool value)
        {
            if (interactionSuspended == value) return;
            interactionSuspended = value;
            if (value) CancelItemDrag();
            gameGuide?.SetEnabled(!value);
            RefreshWindowInput();
            chatView?.SetEnabled(!value && gameGuide == null);
            prompt?.View.SetEnabled(!value);
            SetChatActive(Windows.Current == GameplayWindow.NanoCom);
        }

        public bool CloseWindow()
        {
            if (EditingTranslation) { translationDialog.Cancel(); return true; }
            if (closeAdminPopup != null) { closeAdminPopup(); return true; }
            if (CrocInProgress) return true;
            if (Windows.Current == GameplayWindow.Barber && barberPending == FFOne.Network.ProtocolBarber.Result) return true;
            if (rewardPreview)
            {
                if (pendingRewardSkill == 0 && !string.IsNullOrEmpty(rewardError.text)) EndNanoReward();
                return true;
            }
            if (expandedInvitation) { _=AnswerInvitation(false,true); return true; }
            if (buddyEntry != null) { CloseBuddyEntry(); return true; }
            if (prompt != null) { prompt.Cancel(); return true; }
            if (gameGuide != null) { CloseGuide(true); return true; }
            if (quickMenu != null) { CloseQuickChat(); return true; }
            if (commandHints?.Visible == true) { commandHints.Hide(); return true; }
            if (barberView?.Colors.Close() == true) return true;
            if (CloseInventoryDetail()) return true;
            if (Windows.Current == GameplayWindow.Mentor && mentorPending != 0 && !travelFaulted) return true;
            if (ServiceActive) { _ = CloseService(); return true; }
            if (Windows.Current == GameplayWindow.Trade && TradeWindowActive) { _ = CancelTrade(); return true; }
            if (Windows.Current is GameplayWindow.NpcMissions or GameplayWindow.Journal) { CloseMissionWindow(); return true; }
            if (Windows.Close()) return true;
            if (warpCountdown != null)
            {
                ClearWarpCountdown();
                return true;
            }
            if (worldWelcome == null) return false;
            DismissWorldWelcome();
            return true;
        }

        void Bind(GameplayUiState state)
        {
            if (routeDraft != null && (!state.IsActive || state.MapNumber != routeDraft.map ||
                state.PlayerId != boundState.PlayerId || state.CharacterUid != boundState.CharacterUid))
                ClearRouteDraft();
            Hud.Bind(state);
            if (!state.IsActive || boundState.PlayerId != state.PlayerId || boundState.CharacterUid != state.CharacterUid)
            {
                journalNotice.Clear();
                stationRequest = null;
                mailDraft = null;
                if (Windows.Current == GameplayWindow.Mail || StationRoot != null) Windows.Close();
                ResetHudVisibility();
                districtHud.Reset();
                handInLetters.Clear();
                announcedGuideMail.Clear();
                LoadGuideReceipts(state.CharacterUid);
                guideMails = Array.Empty<GuideMailEntry>();
                mailUnread = 0;
                ClearGuideMailNotices();
            }
            if (!state.IsActive) DismissWorldWelcome();
            UpdateMinimap();
            NanoHud.Bind(state);
            BindActiveNano(state);
            if (Windows.View != null) {
                RefreshInventoryPresentation(Windows.View);
                if (!ReferenceEquals(boundState.Nanos, state.Nanos)) RefreshNanoCollection(Windows.View);
            }
            BindVehicle(boundState, state);
            Hud.SetVisible(state.IsActive);
            if (!state.IsActive || (boundState.IsActive && boundState.PlayerId != state.PlayerId)) rewardCounters.Reset();
            if (!ReferenceEquals(boundState.Inventory, state.Inventory))
                rewardCounters.SetInventoryFull(state.IsActive && state.Inventory.Count != 0 && state.Inventory.All(item => !item.IsEmpty));
            chatView.style.display = state.IsActive ? DisplayStyle.Flex : DisplayStyle.None;
            if (!ReferenceEquals(boundState.Inventory, state.Inventory) || !ReferenceEquals(boundState.Equipment, state.Equipment)) RefreshInventoryItems();
            if (!ReferenceEquals(boundState.Inventory, state.Inventory) || boundState.Taros != state.Taros) RefreshCrocInventory(boundState, state);
            if (!ReferenceEquals(boundState.Bank, state.Bank) || boundState.Taros != state.Taros || boundState.WeaponBattery != state.WeaponBattery || boundState.NanoBattery != state.NanoBattery) RefreshService();
            if (Windows.Current == GameplayWindow.Travel && transportHub != null &&
                (boundState.ActiveTravelVouchers != state.ActiveTravelVouchers || boundState.Taros != state.Taros))
                RefreshTravel();
            bool missionsChanged = state.MissionDataChanged(boundState);
            if (missionsChanged) missionIconsDirty = mapContentsDirty = true;
            if (boundState.CurrentMissionId != state.CurrentMissionId) missionIconsDirty = true;
            if (Windows.Current == GameplayWindow.Map && !Windows.Supports(GameplayWindow.Map)) Windows.Close();
            RefreshMap();
            bool journalChanged = showCompletedMissions
                ? !ReferenceEquals(boundState.CompletedMissions, state.CompletedMissions)
                : missionsChanged || boundState.CurrentMissionId != state.CurrentMissionId;
            if (journalChanged) RefreshJournal();
            if (!ReferenceEquals(boundState.RunningQuests, state.RunningQuests) || !ReferenceEquals(boundState.CompletedMissions, state.CompletedMissions) ||
                !ReferenceEquals(boundState.QuestInventory, state.QuestInventory) || !ReferenceEquals(boundState.Inventory, state.Inventory) ||
                !ReferenceEquals(boundState.Nanos, state.Nanos) || boundState.Guide != state.Guide || boundState.Level != state.Level ||
                boundState.MapNumber != state.MapNumber || boundState.Taros != state.Taros)
            {
                if (socialClient != null && missionsChanged) UpdateGuideMailNotices();
                RefreshMail();
            }
            if (boundState.IsActive != state.IsActive || boundState.IsTutorial != state.IsTutorial) SetChatActive(Windows.Current == GameplayWindow.NanoCom);
            boundState = state;
            if (!state.IsActive) Windows.Close();
        }

        void PlaceWindow()
        {
            var view = Windows.View;
            if (view == null) return;
            if (view.ClassListContains("player-interaction")) return;
            if (Windows.Current is GameplayWindow.NpcMissions or GameplayWindow.Barber) return;
            if (view.ClassListContains("npc-service-root"))
            {
                ScaleServiceMenu(serviceMenuPanel, parent.resolvedStyle.width, parent.resolvedStyle.height);
                return;
            }
            if (Windows.Current == GameplayWindow.Race && raceScreen == RaceScreen.Result)
            {
                PlaceRaceResult(view, parent.resolvedStyle.width, parent.resolvedStyle.height);
                return;
            }
            if (Windows.Current == GameplayWindow.Mentor) return; // Owns the window, backdrop and confirmation transforms.
            if (Windows.Current == GameplayWindow.Mail || Windows.Current == GameplayWindow.CashMall || Windows.Current == GameplayWindow.Race || Windows.Current == GameplayWindow.Travel && (crocView || transportHub != null))
            {
                PlaceInventory(view, parent.resolvedStyle.width, parent.resolvedStyle.height);
                return;
            }
            if (Windows.Current is GameplayWindow.Contacts or GameplayWindow.Admin)
            {
                var panel = FFView.RequireClass<VisualElement>(view,
                    Windows.Current == GameplayWindow.Admin ? "ff-admin-window" : "social-window");
                float w = parent.resolvedStyle.width, h = parent.resolvedStyle.height;
                if (w > 0 && h > 0 && panel.layout.width > 0 && panel.layout.height > 0)
                {
                    float scale = Mathf.Min(RetrobutionLayout.Scale(h), Mathf.Min(w / panel.layout.width, h / panel.layout.height));
                    panel.style.scale = new Scale(new Vector3(scale, scale, 1));
                }
                return;
            }
            if (Windows.Current == GameplayWindow.Travel)
            {
                var socialPanel = view.Q("travel-window");
                const float sw = 880, sh = 630;
                float pw = parent.resolvedStyle.width, ph = parent.resolvedStyle.height;
                if (float.IsFinite(pw) && float.IsFinite(ph) && pw > 0 && ph > 0)
                    FFWidgets.ScaledRect(socialPanel, new Rect(((int)pw - sw) / 2, ((int)ph - sh) / 2, sw, sh), RetrobutionLayout.Scale(ph), new Vector2((int)pw / 2, (int)ph / 2));
                return;
            }
            float width = parent.resolvedStyle.width, height = parent.resolvedStyle.height;
            if (!float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            if (Windows.Current == GameplayWindow.NanoCom) GameplayNanoComView.Place(view, width, height);
            else if (Windows.Current == GameplayWindow.Journal)
                GameplayJournalView.Place(view, FFView.RequireClass<VisualElement>(view, "ff-journal-window"));
            else if (Windows.Current is GameplayWindow.Inventory or GameplayWindow.Nanos or GameplayWindow.Service or GameplayWindow.Trade)
                PlaceInventory(view, width, height);
            else if (Windows.Current == GameplayWindow.Map)
            {
                var panel = FFView.RequireClass<VisualElement>(view, "ff-world-map-window");
                float w = panel.resolvedStyle.width, h = panel.resolvedStyle.height;
                if (!float.IsFinite(w) || !float.IsFinite(h) || w <= 0 || h <= 0) return;
                float scale = Mathf.Min(RetrobutionLayout.Scale(height), width / w);
                FFWidgets.ScaledRect(panel, new Rect((width - w) / 2, (height - h) / 2, w, h), scale,
                    new Vector2((int)width / 2, (int)height / 2));
            }
        }

        static void PlaceInventory(VisualElement view, float width, float height)
        {
            var panel = view.Q(className: "transport-window") ?? view.Q(className: "inventory-window") ?? view.Q("inventory-window");
            if (panel == null || !float.IsFinite(width) || !float.IsFinite(height) || width <= 0 || height <= 0) return;
            float x = ((int)width - 1036) / 2, y = ((int)height - 653) / 2;
            float scale = Mathf.Min(RetrobutionLayout.Scale(height), width / 1060f);
            var pivot = new Vector2((int)width / 2, (int)height / 2);
            FFWidgets.ScaledRect(panel, new Rect(x, y, 1036, 653), scale, pivot);
            if (view.ClassListContains("ff-trade-root"))
            {
                // Both panes share the inventory backdrop, including its width limit on narrow screens.
                var tradePanel = FFView.Require<VisualElement>(view, "trade-window");
                FFWidgets.ScaledRect(tradePanel, new Rect(x + 8, y + 8, 550, 700), scale, pivot);
            }
            if (view.ClassListContains("croc-view"))
            {
                var frame = FFView.RequireClass<VisualElement>(view, "croc-overlay-frame");
                FFWidgets.ScaledRect(frame, new Rect(x, y, 1036, 653), scale, pivot);
            }
            var backdrop = view.Q(className: "transport-backdrop") ?? view.Q(className: "inventory-backdrop") ?? view.Q("inventory-backdrop");
            if (backdrop != null) FFWidgets.ScaledRect(backdrop, new Rect((width - 1920) / 2, (height - 1440) / 2, 1920, 1440), scale, pivot);
        }

        void PlaceMinimap()
        {
            if (minimap.View.parent == Hud.View) GameplayMinimap.Layout(minimap.View, parent.resolvedStyle.width, parent.resolvedStyle.height);
        }

        public void SetCameraHeading(float yaw) => cameraHeading = yaw;
        internal void PresentMap(float yaw)
        {
            SetCameraHeading(yaw);
            UpdateMinimap();
            if (boundState.WorldPosition != session.Snapshot.WorldPosition)
            {
                boundState = session.Snapshot;
                RefreshMap();
            }
        }

        internal void ShowArrivalCaption() => districtHud.ShowArrival(session.Snapshot, language);

        void UpdateMinimap()
        {
            var state = session.Snapshot;
            bool visible = state.IsActive && !state.IsTutorial;
            minimap.View.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            districtHud.Bind(state, language);
            if (!visible) return;
            var position = state.WorldPosition;
            bool showFace = showMinimap || Windows.Current == GameplayWindow.NanoCom;
            minimap.SetFaceVisible(showFace);
            minimap.SetRoundTrip(mapRoundTrip ?? travelClient?.LastRoundTrip ?? -1);
            bool mapAvailable = CurrentMapZone() != RetrobutionMapLayout.Unavailable;
            if (Windows.Current == GameplayWindow.NanoCom && menuMap.enabledSelf != mapAvailable) menuMap.SetEnabled(mapAvailable);
            minimap.Update(position, minimapRatio, state.FusionMatterFraction ?? 0, mapHeading, cameraHeading,
                inside: !mapAvailable);
            bool objectiveChanged = objectiveMissionId != state.CurrentMissionId || !ReferenceEquals(objectiveQuests, state.RunningQuests) ||
                !ReferenceEquals(objectiveInventory, state.QuestInventory) || objectiveLanguage != language;
            if (objectiveChanged)
            {
                mapProjectionDirty = true;
                int? previousTask = trackedQuest?.TaskId;
                objectiveMissionId = state.CurrentMissionId;
                objectiveQuests = state.RunningQuests;
                objectiveInventory = state.QuestInventory;
                objectiveLanguage = language;
                trackedQuest = session.TrackedQuest();
                var rule = TrackedTask;
                CollectObjectiveEnemies(objectiveEnemies, rule, trackedQuest, state.QuestInventory);
                liveEnemyGoal = null;
                objectiveWaypoint = rule?.HasMapMarker == true && rule.WaypointNpc > 0;
                objectiveNpcType = rule?.HasMapMarker != true ? 0 : rule.WaypointNpc > 0 ? rule.WaypointNpc : rule.EndNpc;
                trackedObjective = trackedQuest == null ? null : GameplayUiCatalog.Load().Mission(trackedQuest.TaskId, language);
                // Compare the visible progress without the ticking deadline. Unrelated
                // loot and a fresh copy of the same quest list do not extend the timer.
                string summary = GameplayMissionProgression.TrackerText(trackedObjective, language, trackedQuest, state.QuestInventory);
                if (previousTask != trackedQuest?.TaskId) objectiveMarker = null;
                if (trackedObjective != null && (previousTask != trackedQuest.TaskId || summary != objectiveSummary))
                    objectiveVisibility.Reveal();
                objectiveSummary = summary;
            }
            // PC_LOAD carries no remaining time. Only a live START grant can supply a deadline.
            int? seconds = trackedQuest?.GrantedTimeSeconds > 0 ? MissionTimeRemaining?.Invoke(trackedQuest.TaskId) : null;
            if (objectiveChanged || trackedSeconds != seconds)
            {
                trackedSeconds = seconds;
                trackedProgress = !seconds.HasValue ? objectiveSummary : GameplayMissionProgression.TrackerText(trackedObjective, language, trackedQuest, state.QuestInventory, seconds);
            }
            UpdateObjectiveVisibility();
            mailAlarm.style.display = showFace && Time.unscaledTime < mailAlarmUntil && Windows.Current != GameplayWindow.NanoCom ? DisplayStyle.Flex : DisplayStyle.None;
            if (Time.unscaledTime < mailAlarmUntil) mailAlarm.tintColor = new Color(1, 1, 1, Mathf.Abs(Mathf.Cos(Time.time * Mathf.PI * 2)));
        }

        static bool HasWindowSound(GameplayWindow? window) => window is GameplayWindow.NanoCom or GameplayWindow.Mail
            or GameplayWindow.Service or GameplayWindow.Trade or GameplayWindow.Journal or GameplayWindow.Inventory
            or GameplayWindow.Nanos or GameplayWindow.Map or GameplayWindow.Admin;

        Label mailBadge;

        void RefreshMailBadge() => mailBadge?.EnableInClassList("nanocom-mail-alert--visible", mailUnread > 0 || UnreadGuideMail);

        void RefreshShortcuts()
        {
            RefreshCameraButton();
            if (Windows.Current != GameplayWindow.NanoCom || menuLeave == null) return;
            RefreshMailBadge();
            menuLeave.SetEnabled(SocialAvailable && !socialSending && social.Members.Count > 0);
            menuWarp.SetEnabled(CanWarpAway);
            menuTimeLab.parent.EnableInClassList("nanocom-shortcuts--future", InFuture(session.Snapshot));
            menuTimeLab.SetEnabled(CanVisitTimeLab);
            menuCancelRace.parent.EnableInClassList("nanocom-shortcuts--racing", raceRunning);
            menuCancelRace.SetEnabled(CanCancelRace);
            string warp = warpCountdown != null ? T("ui.ui_controller.cancel") : T("ui.nanocom.action.warp-away");
            if (menuWarpCaption.text != warp) menuWarpCaption.SetCopy(warp);
        }

        internal bool NanoComDrawerReady => Windows.Current == GameplayWindow.NanoCom && menuMap.parent.enabledInHierarchy;

        FFOne.World.NetworkWorldController cameraWorld;
        Label cameraHint;
        bool DetachedCameraActive => cameraWorld && cameraWorld.DetachedCameraActive;

        void RefreshCameraButton()
        {
            bool photo = Windows.Current == GameplayWindow.NanoCom;
            (photo ? menuPhoto : menuCamera)?.SetEnabled(cameraWorld && (photo || AdminAvailable) && cameraWorld.CanEnterDetachedCamera(photo));
        }

        void EnterDetachedCamera(bool photo)
        {
            if (disposed || interactionSuspended || OverlayBlocksInput || selectingTranslation || !cameraWorld ||
                !session.Snapshot.IsActive || session.Snapshot.IsTutorial || DetachedCameraActive ||
                (photo ? Windows.IsOpen && Windows.Current != GameplayWindow.NanoCom : Windows.Current != GameplayWindow.Admin)) return;
            var hint = (Label)FFView.InstantiateClass("ui/views/GameplayPrompt", "ff-camera-hint");
            hint.text = T(photo ? "ui.camera.photo_warning" : "ui.admin.free_camera") + "\n" + T("ui.camera.controls");
            if (!cameraWorld.TryEnterDetachedCamera(photo)) return;
            cameraWorld.DetachedCameraExited += OnDetachedCameraExited;
            cameraHint = hint;
            Windows.Close();
            SetCameraOverlay(true);
            layers.Add(hint, UiLayer.Hint);
            // UI Toolkit's timer keeps running when the photo pauses the simulation.
            hint.schedule.Execute(hint.RemoveFromHierarchy).StartingIn(4500);
        }

        void OnDetachedCameraExited()
        {
            cameraWorld.DetachedCameraExited -= OnDetachedCameraExited;
            cameraHint.RemoveFromHierarchy();
            cameraHint = null;
            SetCameraOverlay(false);
            lastWindowChangeFrame = Time.frameCount;
            InputGateChanged?.Invoke();
        }

        void SetCameraOverlay(bool hidden)
        {
            // A separate class preserves the player's /hideui choice.
            layers.Host(UiLayer.Hud).EnableInClassList("ff-camera-hidden", hidden);
            layers.Host(UiLayer.Notification).EnableInClassList("ff-camera-hidden", hidden);
            layers.Host(UiLayer.CombatFrame).EnableInClassList("ff-camera-hidden", hidden);
            if (worldWaypoint) worldWaypoint.SetActive(!hidden);
            RefreshMissionNotificationVisibility();
        }

        void LocalizeNanoCom(VisualElement root)
        {
            GameplayNanoComView.Localize(root, language);
            var timeLabCaption = FFView.RequireClass<Label>(menuTimeLab, "nanocom-label-time-lab");
            timeLabCaption.SetCopy(T("ui.nanocom.time_lab.action"));
            FFWidgets.AutoFit(timeLabCaption, buttonLabel: true);
            var photoCaption = FFView.RequireClass<Label>(menuPhoto, "nanocom-label-photo");
            photoCaption.SetCopy(T("ui.nanocom.action.photo"));
            FFWidgets.AutoFit(photoCaption, buttonLabel: true);
            var cancelCaption = FFView.RequireClass<Label>(menuCancelRace, "nanocom-label-race-cancel");
            cancelCaption.text = FFStyle.Caption(ServiceText("race_cancel")).Trim();
            FFWidgets.AutoFit(cancelCaption, buttonLabel: true);
            FFView.RequireClass<Label>(menuAdmin, "nanocom-label-admin").SetCopy(T("ui.ui_controller.admin_menu"));
        }

        VisualElement GetNanoCom()
        {
            // An explicit refresh replaces the attached view. Ordinary opens reuse its bindings.
            if (nanoComSlide != null && nanoComSlide.Root.parent == null) return nanoComSlide.Root;
            var root = GameplayNanoComView.Instantiate();
            GameplayNanoComView.BindFullscreen(root, toggleFullscreen);
            GameplayNanoComView.BindZoom(root, () => minimapRatio, ratio => {
                minimapRatio = ratio;
                playSound?.Invoke("button");
                UpdateMinimap();
            });
            menuLeave = Bind("leave", () => _ = SocialSend(() => socialClient.LeaveGroupAsync(socialToken)));
            menuWarp = Bind("warp-away", ToggleWarpAway);
            menuTimeLab = Bind("time-lab", VisitTimeLab);
            menuVehicle = Bind("vehicle", () => { Windows.Close(); _ = ToggleVehicle(); });
            menuPhoto = Bind("photo", () => EnterDetachedCamera(true));
            menuCancelRace = Bind("race-cancel", ConfirmRaceCancellation);
            menuVehicleCaption = FFView.RequireClass<Label>(menuVehicle, "nanocom-label-vehicle");
            menuWarpCaption = FFView.RequireClass<Label>(menuWarp, "nanocom-label-warp-away");
            menuVehicle.SetEnabled(false);
            menuAdmin = Navigate("admin", GameplayWindow.Admin);
            menuMarkPoint = Bind("mark-point", MarkRoutePoint);
            routeShortcutLabel = FFView.RequireClass<Label>(menuMarkPoint, "nanocom-label-mark-point");
            FFWidgets.AutoFit(routeShortcutLabel, buttonLabel: true);
            Navigate("inventory", GameplayWindow.Inventory);
            Navigate("journal", GameplayWindow.Journal);
            var mail = Navigate("mail", GameplayWindow.Mail);
            mailBadge = FFView.RequireClass<Label>(mail, "nanocom-mail-alert");
            RefreshMailBadge();
            menuMap = Navigate("map", GameplayWindow.Map);
            Bind("guide", () => OpenGuide());
            Bind("settings", () => { Windows.Close(); settings?.Invoke(); });
            Bind("quit", () => quit?.Invoke());
            Bind("close", () => Windows.Close());
            LocalizeNanoCom(root);
            nanoComSlide = new GameplayNanoComView.Slide(root);
            return root;

            Button Navigate(string role, GameplayWindow id)
            {
                var button = Bind(role, () => { if (id == GameplayWindow.Mail) OpenMail(); else Windows.Open(id); });
                button.SetEnabled(Windows.Supports(id));
                return button;
            }

            Button Bind(string role, Action run)
            {
                var button = GameplayNanoComView.Action(root, role);
                button.clicked += () => { playSound?.Invoke("button"); run(); };
                return button;
            }
        }

        Button ActionButton(VisualElement root, string name, Action action, string cue = null)
        {
            var button = FFView.Require<Button>(root, name);
            if (cue != null) button.clicked += () => playSound?.Invoke(cue);
            button.clicked += action;
            var label = button.Q<Label>(name + "-label");
            if (label != null)
            {
                if (!string.IsNullOrEmpty(label.text)) label.text = Caption(name, label.text);
            }
            return button;
        }

        string Caption(string name, string fallback) => language == "ru" && name == "close" ? "ЗАКРЫТЬ" : fallback;

        public void Dispose()
        {
            if (disposed) return;
            if (DetachedCameraActive) cameraWorld.ExitDetachedCamera();
            if (hideHud) layers.Host(UiLayer.Hud).RemoveFromClassList("ff-hud--hidden");
            disposed = true;
            stationRequest = null;
            RequestNanoSlot = null;
            mailDraft = null;
            RequestSendMail = null;
            DisposeTranslations();
            FinishChatResize();
            CloseGuide(false);
            DisposeTrade();
            DisposeServices();
            DisposeSocial();
            ReleaseRace();
            session.Vehicle.Resolved -= VehicleResolved;
            afterDismount = null;
            EndNanoReward();
            ClearWarpCountdown();
            DisposeMissionDialogue();
            ClearRouteDraft();
            ClearAdminMissionEdits();
            foreach (var npc in editedNpcs) npc.Dialogue = null;
            editedNpcs.Clear();
            presenceTimer?.Pause();
            presenceTimer = null;
            if (worldWaypoint) UnityEngine.Object.Destroy(worldWaypoint);
            DisposeWorldAnnotations();
            ShowLauncher(false, 0);
            targetHud.SetPlayerPortrait(null);
            hudStatus.RemoveFrame();
            foreach (var texture in waypointArt.Values) UnityEngine.Rendering.CoreUtils.Destroy(texture);
            waypointArt.Clear();
            travelClient = null;
            CancelItemDrag(); itemSlots.Clear();
            parent.UnregisterCallback(geometry);
            parent.UnregisterCallback<KeyDownEvent>(OnInvitationKey, TrickleDown.TrickleDown);
            session.ContentChanged -= Bind;
            session.Inventory.Resolved -= OnInventoryResult;
            session.Inventory.Combined -= ReceiveCroc;
            session.MissionEdge -= OnNpcMissionEdge;
            session.AutomaticMissionSelection -= TrackSelectedMission;
            session.ServerError -= OnMissionError;
            session.RewardReceived -= rewardCounters.Receive;
            session.RewardReceived -= CheckRewardHints;
            session.QuestLootReceived -= rewardCounters.QueueQuestLoot;
            session.RewardReceived -= ShowRewardChat;
            rewardCounters.Remove();
            Windows.Changed -= WindowChanged;
            nanoComSlide?.Cancel();
            layers.Host(UiLayer.Hud).RemoveFromClassList("ff-hud--journal");
            ChatResized = null;
            ChatVisibilityChanged = null;
            layers.Host(UiLayer.Hud).RemoveFromClassList("ff-hud--conversation");
            Windows.Dispose(); Hud.Dispose(); NanoHud.Dispose(); chatView.RemoveFromHierarchy();
            if (gameplayStyle) parent.styleSheets.Remove(gameplayStyle);
            InputGateChanged = null; InventoryAvatarChanged = null; Error = null;
            InventoryRotationRequested = null;
        }
    }
}

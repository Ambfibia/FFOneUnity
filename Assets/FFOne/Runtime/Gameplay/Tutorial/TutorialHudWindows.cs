using System;
using FFOne.UI;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tutorial
{
    public sealed partial class TutorialController
    {
        const string TutorialNpcArt = "ui/en/gameplay/mission/npc/";
        enum TutorialPointerDirection { Right, Left, Up, Down }
        VisualElement tutorialWindowHintTarget;
        TutorialPointerDirection tutorialWindowHintDirection;
        bool tutorialJournalArchive;
        internal VisualElement GamepadWindow => tutorialWindow;
        bool TutorialMissionSelect => Stage.Chapter == 3 && Stage.Step is 3 or 16 ||
            Stage.Chapter == 4 && (Stage.Step == 109 || Stage.Step == 2 && !missionSelected);
        bool TutorialMissionAccept => Stage.Chapter == 3 && Stage.Step == 101 ||
            Stage.Chapter == 4 && Stage.Step == 2 && missionSelected;
        bool TutorialMissionReward => Stage.Chapter == 3 && Stage.Step == 17;
        bool TutorialWarpOpen => interacting is 1009 or 1012 or 4001;
        bool TutorialBriefingOpen => interacting == 1005 && Stage.Chapter == 3 && Stage.Step is 102 or 18 ||
            interacting == 1007 && Stage.Chapter == 4 && Stage.Step is 101 or 102;
        bool TutorialServiceOpen => TutorialWarpOpen || TutorialBriefingOpen;
        bool TutorialServiceCanClose => TutorialWarpOpen ? pendingWarp < 0 : TutorialBriefingOpen && TutorialWindowCanClose;
        bool TutorialWindowCanClose => interacting == 0 ? Stage.Chapter != 3 || Stage.Step >= 12
            : Stage.Chapter == 3 && (Stage.Step == 102 || Stage.Step == 18) || Stage.Chapter == 4 && Stage.Step == 102;
        int TutorialMissionTask => currentTask > 0 ? currentTask : Stage.Chapter == 3 ? 2248 : 2250;

        void RebuildTutorialWindow()
        {
            bool wasOpen = tutorialWindow != null;
            bool wasJournal = tutorialWindowPanel?.ClassListContains("ff-journal-window") == true;
            tutorialWindowHintTarget = null;
            tutorialWindowHintDirection = TutorialPointerDirection.Right;
            if (!journal) tutorialJournalArchive = false;
            if (tutorialMinimap != null && tutorialMinimap.parent != tutorialHudRoot) tutorialHudRoot.Add(tutorialMinimap);
            bool showHud = interacting == 0 && !journal;
            var gameplayDisplay = showHud ? DisplayStyle.Flex : DisplayStyle.None;
            if (tutorialMinimap != null) tutorialMinimap.style.display = gameplayDisplay;
            if (tutorialNanoHud != null) tutorialNanoHud.View.style.display = gameplayDisplay;
            tutorialHud?.SetVisible(showHud);
            tutorialWindow?.RemoveFromHierarchy(); tutorialWindow = tutorialWindowPanel = null;
            if (interacting != 0)
            {
                if (!actors.TryGetValue(interacting, out var actor) || !actor) { interacting = 0; return; }
                if (TutorialServiceOpen) BuildTutorialService(Localized("content.npc." + actor.NpcType + ".name"));
                else if (TutorialMissionSelect) BuildTutorialNpcMission(actor.NpcType);
                else BuildTutorialJournal(true);
            }
            else if (journal) BuildTutorialJournal(false);
            else if (mainMenu) BuildTutorialNanoCom();
            if (tutorialWindow != null)
            {
                tutorialHudRoot.Add(tutorialWindow);
                tutorialWindow.Query<ScrollView>().ForEach(scroll => scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden);
                tutorialWindow.RegisterCallback<PointerDownEvent>(_ => hudInputFrame = Time.frameCount, TrickleDown.TrickleDown);
                if (TutorialBriefingOpen) missionBubble?.BringToFront();
            }
            // NanoCom hosts the disk at local (0,0) with unit scale. Closing the menu
            // also needs layout, even when the size of the HUD has not changed.
            LayoutTutorialHud();
            if (tutorialWindow == null)
            {
                if (wasOpen) playHudSound?.Invoke("close_screen");
            }
            else if (!wasOpen || !wasJournal && tutorialWindowPanel.ClassListContains("ff-journal-window"))
                playHudSound?.Invoke("open_screen");
        }

        void BuildTutorialNanoCom()
        {
            tutorialWindow = GameplayNanoComView.Instantiate();
            tutorialWindowPanel = GameplayNanoComView.Panel(tutorialWindow);
            GameplayNanoComView.Localize(tutorialWindow, Language);
            GameplayNanoComView.BindZoom(tutorialWindow, delta => TutorialUiAction(() =>
            {
                tutorialMapRatio = Mathf.Clamp(tutorialMapRatio + delta, 4, 16);
                TickTutorialMinimap();
            }, rebuild: false, cue: delta < 0 ? "zoom_in" : "zoom_out"), Stage.Allows(8));
            GameplayNanoComView.AttachMinimap(tutorialWindow, tutorialMinimap);
            foreach (string name in new[] { "inventory", "mail", "map", "settings", "guide", "quit", "leave", "warp-away", "vehicle" })
                GameplayNanoComView.Action(tutorialWindow, name).SetEnabled(false);
            var journalButton = GameplayNanoComView.Action(tutorialWindow, "journal");
            journalButton.SetEnabled(Stage.Allows(11));
            journalButton.clicked += () => TutorialUiAction(() => { if (Stage.Allows(11)) { journal = true; mainMenu = false; } });
            if (Stage.Chapter == 3 && Stage.Step == 7) tutorialWindowHintTarget = journalButton;
            GameplayNanoComView.Action(tutorialWindow, "close").clicked += () => TutorialUiAction(() => mainMenu = false);

        }

        void BuildTutorialNpcMission(int npcType)
        {
            tutorialWindow = GameplayNpcMissionView.Instantiate();
            tutorialWindowPanel = FFView.RequireClass<VisualElement>(tutorialWindow, "npc-mission-panel");
            var rule = WorldMissionCatalog.Load().Find(TutorialMissionTask);
            var empty = Array.Empty<WorldMissionDefinition>();
            var selectable = rule == null ? empty : new[] { rule };
            GameplayNpcMissionView.Bind(tutorialWindow, Localized("content.npc." + npcType + ".name"), Language,
                selectable, empty,
                _ => TutorialUiAction(() =>
                {
                    if (!TutorialMissionSelect) return;
                    missionSelected = true;
                    instruction = "";
                }),
                () => TutorialUiAction(CloseTutorialMission),
                FFWidgets.Texture("ui/en/gameplay/journal/world_icon"));
            tutorialWindowHintTarget = tutorialWindow.Q<Button>(className: "npc-mission-option");
        }

        void BuildTutorialService(string npcName)
        {
            const string view = "ui/views/Retrobution/MissionJournal";
            tutorialWindow = FFView.InstantiateClass(view, "npc-service-root");
            tutorialWindow.EnableInClassList("npc-service-root--russian", Russian);
            tutorialWindowPanel = FFView.RequireClass<VisualElement>(tutorialWindow, "npc-service-window");
            tutorialWindowPanel.AddToClassList("npc-service-window--compact");
            var title = FFView.RequireClass<Label>(tutorialWindowPanel, "npc-service-name");
            title.text = TutorialWarpOpen ? FFStyle.Caption(npcName) : npcName;
            FFWidgets.AutoFit(title);
            var rows = FFView.RequireClass<VisualElement>(tutorialWindowPanel, "npc-service-rows");
            if (TutorialWarpOpen)
            {
                var warp = AddAction(Russian ? "ПЕРЕМЕСТИТЬСЯ" : "WARP", "npcicon_warp", RequestWarp, pendingWarp < 0);
                if (warp.enabledSelf) tutorialWindowHintTarget = warp;
            }
            var close = AddAction(Russian ? "ЗАКРЫТЬ" : "CLOSE", "npcicon_exit", CloseTutorialService, TutorialServiceCanClose);
            if (TutorialBriefingOpen && TutorialServiceCanClose)
            {
                tutorialWindowHintTarget = close;
                tutorialWindowHintDirection = TutorialPointerDirection.Left;
            }
            var corner = FFView.RequireClass<Button>(tutorialWindowPanel, "npc-service-close");
            corner.SetEnabled(TutorialServiceCanClose);
            corner.clicked += () => TutorialUiAction(CloseTutorialService);

            Button AddAction(string caption, string icon, Action action, bool enabled)
            {
                var button = (Button)FFView.InstantiateClass(view, "npc-service-action");
                button.text = caption;
                FFView.RequireClass<Image>(button, "npc-service-icon").image = FFWidgets.Texture(TutorialNpcArt + icon);
                button.SetEnabled(enabled);
                button.clicked += () => TutorialUiAction(action);
                rows.Add(button);
                FFWidgets.AutoFit(button);
                return button;
            }
        }

        void CloseTutorialService()
        {
            if (!TutorialServiceCanClose) return;
            if (TutorialWarpOpen) PlayServiceVoice("Farewell");
            if (TutorialBriefingOpen)
            {
                instruction = "";
                voiceSubtitles.Clear();
            }
            interacting = 0;
        }

        void BuildTutorialJournal(bool npc)
        {
            tutorialWindow = FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "ff-journal-root");
            tutorialWindow.AddToClassList("ff-journal-root--tutorial");
            tutorialWindowPanel = FFView.RequireClass<VisualElement>(tutorialWindow, "ff-journal-window");
            var catalog = GameplayUiCatalog.Load();
            var content = catalog.Mission(TutorialMissionTask, Language);
            GameplayJournalView.Localize(tutorialWindow, Language);
            bool offering = npc && (TutorialMissionAccept || Stage.Chapter == 3 && Stage.Step == 100);
            bool rewardView = npc && TutorialMissionReward;
            var rules = WorldMissionCatalog.Load();
            var rule = rules.Find(TutorialMissionTask);
            bool archived = !npc && tutorialJournalArchive;
            var listed = archived ? Stage.Chapter >= 4 ? rules.Find(2249) : null
                : currentTask <= 0 ? null : rules.Find(currentTask);
            var listedContent = listed == null ? null : catalog.Mission(listed.TaskId, Language);
            if (!archived && (npc || listed != null)) ShowDetails(rule, content, offering, rewardView, false);
            else if (listed != null) ShowDetails(listed, listedContent, false, false, true);
            if (offering)
            {
                var decline = FFView.RequireClass<Button>(tutorialWindow, "ff-tutorial-mission-decline");
                decline.text = Russian ? "ОТКЛОНИТЬ" : "DECLINE";
                decline.SetEnabled(TutorialMissionAccept);
                decline.clicked += () => TutorialUiAction(DeclineTutorialOffer);
            }
            var activeTab = FFView.RequireClass<Button>(tutorialWindow, "ff-tab-active");
            var completedTab = FFView.RequireClass<Button>(tutorialWindow, "ff-tab-completed");
            GameplayJournalView.SetArchive(tutorialWindow, archived);
            bool tabsEnabled = !npc && TutorialWindowCanClose;
            activeTab.SetEnabled(tabsEnabled);
            completedTab.SetEnabled(tabsEnabled);
            activeTab.clicked += () => TutorialUiAction(() => tutorialJournalArchive = false, cue: "tab_click01");
            completedTab.clicked += () => TutorialUiAction(() => tutorialJournalArchive = true, cue: "tab_click01");
            FFView.RequireClass<Button>(tutorialWindow, "ff-journal-action-help").SetEnabled(false);
            var close = FFView.RequireClass<Button>(tutorialWindow, "ff-journal-action-close");
            close.SetEnabled(TutorialWindowCanClose || npc && (TutorialMissionAccept || TutorialMissionReward));
            close.clicked += () => TutorialUiAction(() =>
            {
                if (npc && (TutorialMissionAccept || TutorialMissionReward)) CloseTutorialMission();
                else if (TutorialWindowCanClose)
                {
                    if (npc) interacting = 0;
                    else journal = false;
                }
            });

            VisualElement row = null;
            int type = listed?.MissionType ?? 0;
            BindCategory("nano", 1, type == 2);
            BindCategory("guide", 1, type == 1);
            BindCategory("world", 4, listed != null && type is not (1 or 2));
            if (Stage.Chapter == 3 && !archived)
            {
                tutorialWindowHintTarget = Stage.Step switch
                {
                    8 => row,
                    9 => tutorialWindow.Q(className: "mission-contact-location"),
                    10 => tutorialWindow.Q(className: "mission-description-copy"),
                    11 => tutorialWindow.Q(className: "ff-mission-reward-card"),
                    12 => close,
                    _ => null
                };
                tutorialWindowHintDirection = Stage.Step switch
                {
                    8 => TutorialPointerDirection.Up,
                    12 => TutorialPointerDirection.Right,
                    _ => TutorialPointerDirection.Left
                };
            }
            if (npc)
            {
                if (offering || TutorialMissionReward)
                {
                    string caption = TutorialMissionReward ? GameplayJournalView.CompletionCaption(Language)
                        : (Russian ? "ПРИНЯТЬ" : "ACCEPT");
                    var accept = GameplayJournalView.PrimaryAction(tutorialWindow, caption, () => TutorialUiAction(() =>
                    {
                        if (TutorialMissionAccept) accepted = true;
                        else if (TutorialMissionReward) rewardClaimed = true;
                    }), completion: TutorialMissionReward);
                    bool enabled = TutorialMissionAccept || TutorialMissionReward;
                    accept.SetEnabled(enabled);
                    if (enabled)
                    {
                        tutorialWindowHintTarget = accept;
                        tutorialWindowHintDirection = TutorialPointerDirection.Down;
                    }
                }
            }

            void BindCategory(string category, int capacity, bool hasEntry)
            {
                var group = FFView.RequireClass<VisualElement>(tutorialWindow, "ff-tutorial-mission-category--" + category);
                FFView.RequireClass<Label>(group, "ff-tutorial-mission-category-title").text =
                    Localized("ui.mission.journal.category." + category);
                int count = hasEntry ? 1 : 0;
                FFView.RequireClass<Label>(group, "ff-tutorial-mission-category-count").text = archived ? count.ToString() : $"{count}/{capacity}";
                var rows = FFView.RequireClass<VisualElement>(group, "ff-tutorial-mission-category-rows");
                if (hasEntry)
                {
                    Action select = npc ? null : () => TutorialUiAction(() => ShowDetails(listed, listedContent, false, false, archived), rebuild: false);
                    row = GameplayJournalView.AddRow(tutorialWindow, listedContent?.Title ?? "",
                        archived ? listedContent?.CompletedSummary ?? "" : listedContent?.Objective ?? "",
                        select, tracked: !archived, rule: listed, destination: rows, language: Language);
                    GameplayJournalView.SelectRow(tutorialWindow, row);
                }
                if (archived) return;
                for (int i = count; i < capacity; i++)
                {
                    var slot = new VisualElement { pickingMode = PickingMode.Ignore };
                    slot.AddToClassList("ff-tutorial-mission-slot");
                    rows.Add(slot);
                }
            }

            void ShowDetails(WorldMissionDefinition detailsRule, GameplayMissionPresentation presentation, bool offer, bool reward, bool archive)
            {
                var rewards = presentation?.Rewards;
                if (rewards?.HasAny != true && detailsRule?.NextTask > 0)
                {
                    var turnIn = rules.Find(detailsRule.NextTask);
                    if (turnIn?.MissionId == detailsRule.MissionId)
                        rewards = catalog.Mission(turnIn.TaskId, Language)?.Rewards;
                }
                string description = offer ? presentation?.OfferDescription
                    : archive ? presentation?.CompletedSummary : reward ? presentation?.CompletionDescription : presentation?.ActiveDescription;
                string details = offer || reward || archive
                    ? (string.IsNullOrWhiteSpace(description) ? presentation?.Objective ?? "" : description)
                    : TutorialMissionDescription(presentation, description);
                GameplayJournalView.ShowDetails(tutorialWindow, detailsRule, presentation?.Title ?? "",
                    details, Language, offer, reward || archive, rewards, archived: archive);
                GameplayJournalView.BindContact(tutorialWindow, detailsRule?.JournalNpc ?? 0,
                    CharacterLocations.JournalLocation(CharacterLocations.ResolveWorld(StartPosition), Language), Language);
            }
        }

        void CloseTutorialMission()
        {
            if (interacting == 0) return;
            if (TutorialMissionAccept)
            {
                DeclineTutorialOffer();
                return;
            }
            if (!TutorialMissionSelect && !TutorialMissionReward) return;
            // Restore the talk step so the same NPC can reopen the menu.
            int talkStep = (Stage.Chapter, Stage.Step) switch
            {
                (3, 16 or 17) => 14,
                (4, 109) => 9,
                _ => 1
            };
            interacting = 0;
            SetStage(Stage.Chapter, talkStep);
        }

        void DeclineTutorialOffer()
        {
            if (!TutorialMissionAccept) return;
            SetStage(Stage.Chapter, Stage.Chapter == 3 ? 3 : 2);
        }

        public static string TutorialMissionDescription(GameplayMissionPresentation content, string description)
        {
            string objective = content?.Objective ?? "";
            if (string.IsNullOrWhiteSpace(description) || description == objective) return objective;
            return string.IsNullOrWhiteSpace(objective) ? description : objective + "\n\n" + description;
        }
    }
}

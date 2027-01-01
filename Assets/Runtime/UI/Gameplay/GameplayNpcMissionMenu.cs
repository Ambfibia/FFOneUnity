using System.Linq;
using FFOne.Content;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        const string NpcMissionTree = "ui/views/Retrobution/MissionJournal";
        WorldEntity missionMenuNpc;
        GameplayWindow? missionMenuParent;
        VisualElement nextMissionMenu;

        internal void OpenNpcConversation(WorldEntity npc)
        {
            if (npc == null || npc.Kind != WorldEntityKind.Npc || npc.Hp <= 0 || npc.Hidden || !npc.Interactable) return;
            // A journal round trip replaces the mission list. Keep the service
            // menu that opened it for as long as the same conversation lasts.
            if (npc == conversationNpc && Windows.Current is (GameplayWindow.NpcServices or GameplayWindow.Travel) &&
                Windows.View.ClassListContains("npc-service-root"))
                missionMenuParent = Windows.Current;
            nextMissionMenu = FFView.OptionalClass(NpcMissionTree, "npc-mission-screen");
            if (nextMissionMenu == null) { OpenNpcMissions(npc); return; }
            missionMenuNpc = npc;
            Windows.Open(GameplayWindow.NpcMissions);
        }

        bool ShowServiceMissions(WorldEntity npc) =>
            MissionRules.HasNpcMissions(npc.NpcType, WorldMissionCatalog.Load(), session.Snapshot);

        void CloseMissionWindow()
        {
            // Reopening the existing hub avoids repeating transport registration.
            var npc = Windows.Current == GameplayWindow.Journal ? missionNpc : missionMenuNpc;
            if (missionMenuParent is GameplayWindow parent && npc == conversationNpc &&
                npc is { Hp: > 0, Hidden: false, Interactable: true } && Windows.Open(parent)) return;
            Windows.Close();
        }

        VisualElement BuildNpcMissionMenu()
        {
            var root = nextMissionMenu ?? FFView.InstantiateClass(NpcMissionTree, "npc-mission-screen");
            nextMissionMenu = null;
            var npc = missionMenuNpc;
            var name = LocalizationCatalog.Lookup("content.npc." + npc.NpcType + ".name",language);
            if (name.StartsWith("content.npc.")) name = WorldNpcCatalog.Load().Find(npc.NpcType)?.Name ?? "";
            var rules = WorldMissionCatalog.Load();
            var state = session.Snapshot;
            var active = state.RunningQuests.Select(q => rules.Find(q.TaskId))
                .Where(r => MissionRules.IsMissionContact(r, npc.NpcType));
            var offers = rules.Tasks.Where(r => r.GiverNpc == npc.NpcType && MissionRules.MissionOffered(r, rules, state));
            root.userData = GameplayNpcMissionView.Bind(root, name, language, active, offers,
                task => SelectNpcMission(task, npc), CloseMissionWindow);
            return root;
        }

        void SelectNpcMission(int task, WorldEntity npc)
        {
            if (!CanSubmitMission || Windows.Current != GameplayWindow.NpcMissions ||
                npc != missionMenuNpc || npc.Hidden || !npc.Interactable || npc.Hp <= 0) return;
            playSound?.Invoke("button");
            var rules = WorldMissionCatalog.Load();
            var rule = rules.Find(task);
            if (rule == null) return;
            var state = session.Snapshot;
            if (endMission != null && MissionRules.CanHandInDirectly(rule, npc.NpcType, state))
            {
                _ = MissionCommand(() => session.SubmitMissionEndAsync(task, false, () => endMission(task, npc.Id)));
                return;
            }
            var quest = state.RunningQuests.FirstOrDefault(q => q.TaskId == task);
            if (quest == null && (rule.GiverNpc != npc.NpcType || !MissionRules.MissionOffered(rule, rules, state))) return;
            if (quest != null && !MissionRules.CanTurnIn(rule, npc.NpcType, quest, state))
            {
                OpenMissionJournal(task, missionMenuParent.HasValue ? npc : null, false);
                return;
            }
            OpenMissionReward(task, npc);
        }

        void OnNpcMissionEdge(int task, GameplayMissionEdge edge)
        {
            if (WorldMissionCatalog.Load().Find(task)?.IsTechnical == true)
            {
                if (technicalMissionSounds && ChatCommandCatalog.HasAdminAccess(chatUserLevel))
                {
                    if (edge == GameplayMissionEdge.Start) playSound?.Invoke("mission_accepted");
                    if (edge is GameplayMissionEdge.Success or GameplayMissionEdge.Complete)
                        playSound?.Invoke(GameplayMissionProgression.CompletionSound(edge == GameplayMissionEdge.Complete));
                }
                return;
            }
            // ProcessStartSucc offers the map hint after TASK_START_SUCC, including
            // follow-up tasks. The first-use flag suppresses subsequent offers.
            if (edge == GameplayMissionEdge.Start) CheckFirstUse(15);
            if (edge is GameplayMissionEdge.Success or GameplayMissionEdge.Complete)
                playSound?.Invoke(GameplayMissionProgression.CompletionSound(edge == GameplayMissionEdge.Complete));

            if (Windows.Current == GameplayWindow.Journal && missionDialog && task == selectedMissionTask)
            {
                var npc = missionNpc;
                if (npc != null && !npc.Hidden && npc.Interactable && npc.Hp > 0) OpenNpcConversation(npc);
                else Windows.Close();
                if (edge == GameplayMissionEdge.Start)
                {
                    playSound?.Invoke("mission_accepted");
                    if (session.Snapshot.CurrentMissionId == 0 && trackMission != null)
                    {
                        int mission = WorldMissionCatalog.Load().Find(task).MissionId;
                        _ = SendMissionCommand(() => session.SelectMissionAsync(mission, trackMission, true));
                    }
                }
                return;
            }
            if (Windows.Current != GameplayWindow.NpcMissions || missionMenuNpc == null) return;
            var rule = WorldMissionCatalog.Load().Find(task);
            if (!MissionRules.IsMissionContact(rule, missionMenuNpc.NpcType) && rule?.GiverNpc != missionMenuNpc.NpcType) return;
            Windows.Refresh();
        }
    }

    internal static class GameplayNpcMissionView
    {
        internal static VisualElement Instantiate() => FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "npc-mission-screen");

        // NpcIconMode.pMissionIcon in sharedassets0.assets (1397), slots 1..5.
        // The same-named textures under guide/ are portraits, not these emblems.
        internal static System.Collections.Generic.IReadOnlyList<string> OptionIcons { get; } = new[]
        {
            "ui/en/gameplay/journal/world_banner",
            "ui/en/gameplay/mission/npc/edd_icon",    // 540
            "ui/en/gameplay/mission/npc/dexter_icon", // 327
            "ui/en/gameplay/mission/npc/mojo_icon",   // 176
            "ui/en/gameplay/mission/npc/ben_icon",    // 121
            "ui/en/gameplay/mission/npc/compu_icon"   // 556
        };

        internal static string OptionIconAddress(WorldMissionDefinition mission)
        {
            int guide = mission.MissionType == 1 ? mission.RequiredGuide : 0;
            return OptionIcons[guide > 0 && guide < OptionIcons.Count ? guide : 0];
        }

        // Leave a gap beside a centred, multi-line greeting.
        internal static float PanelCenter(float width, float scale)
        {
            float halfPanel = RetrobutionLayout.MissionPanelWidth * .5f * scale;
            float gap = RetrobutionLayout.ConversationGap * scale;
            float besideSpeech = (width + RetrobutionLayout.GreetingWidth * scale) * .5f + gap + halfPanel;
            return Mathf.Clamp(besideSpeech, width * .75f, width - halfPanel - gap);
        }

        internal static VisualElement Bind(VisualElement root, string name, string language,
            System.Collections.Generic.IEnumerable<WorldMissionDefinition> active, System.Collections.Generic.IEnumerable<WorldMissionDefinition> offers,
            System.Action<int> select, System.Action close, bool tutorial = false)
        {
            var panel = FFView.RequireClass<VisualElement>(root, "npc-mission-panel");
            var title = FFView.RequireClass<Label>(panel, "npc-mission-name");
            title.text = name;
            FFWidgets.AutoFit(title);
            var catalog = GameplayUiCatalog.Load();
            bool hasActive = Populate("npc-mission-active", "npc-mission-active-heading", LocalizationCatalog.Lookup("ui.npc_mission_menu.active_missions", language), active);
            bool hasOffers = Populate("npc-mission-offers", "npc-mission-offer-heading", LocalizationCatalog.Lookup("ui.npc_mission_menu.available_missions", language), offers);
            var body = FFView.RequireClass<ScrollView>(panel, "npc-mission-body");
            body.EnableInClassList("npc-mission-body--both", hasActive && hasOffers);
            panel.EnableInClassList("npc-mission-panel--empty", !hasActive && !hasOffers);
            var closeButton = FFView.RequireClass<Button>(panel, "npc-mission-close");
            closeButton.text = LocalizationCatalog.Lookup("ui.npc_mission_menu.close", language);
            var corner = FFView.RequireClass<Button>(panel, "npc-mission-corner");
            closeButton.SetEnabled(close != null);
            corner.SetEnabled(close != null);
            if (close != null)
            {
                closeButton.clicked += close;
                corner.clicked += close;
            }
            if (tutorial) return panel;
            root.RegisterCallback<GeometryChangedEvent>(_ => {
                float width = root.resolvedStyle.width;
                float height = root.resolvedStyle.height;
                if (float.IsFinite(width) && width > 0 && float.IsFinite(height) && height > 0)
                {
                    float scale = RetrobutionLayout.MissionScale(width, height);
                    panel.style.scale = new Scale(new Vector3(scale, scale, 1));
                    panel.style.left = PanelCenter(width, scale);
                }
            });
            return panel;

            bool Populate(string listClass, string titleClass, string caption, System.Collections.Generic.IEnumerable<WorldMissionDefinition> entries)
            {
                var list = FFView.RequireClass<VisualElement>(panel,listClass);
                var heading = FFView.RequireClass<Label>(panel,titleClass);
                heading.text = caption;
                foreach (var rule in entries)
                {
                    var row = (Button)FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "npc-mission-option");
                    FFView.RequireClass<Label>(row, "npc-mission-option-title").text = catalog.Mission(rule.TaskId, language)?.Title ?? "";
                    var icon = FFView.RequireClass<Image>(row, "npc-mission-option-icon");
                    string address = tutorial ? OptionIcons[0] : OptionIconAddress(rule);
                    icon.image = FFWidgets.Texture(address);
                    // The banner preserves the blue antialiased rim. The standalone
                    // 17 px copy has a white matte around the same emblem.
                    if (address == OptionIcons[0] && icon.image)
                    {
                        icon.AddToClassList("npc-mission-option-icon--world");
                        icon.scaleMode = ScaleMode.StretchToFill;
                        icon.sourceRect = new UnityEngine.Rect(0, 10, 17, 17);
                    }
                    row.clicked += () => select(rule.TaskId);
                    list.Add(row);
                }
                bool populated = list.childCount > 0;
                list.style.display = heading.style.display = populated ? DisplayStyle.Flex : DisplayStyle.None;
                return populated;
            }
        }
    }
}

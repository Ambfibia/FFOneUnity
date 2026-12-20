using System.Linq;
using FFOne.Content;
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
        VisualElement nextMissionMenu;

        internal void OpenNpcConversation(WorldEntity npc)
        {
            if (npc == null || npc.Kind != WorldEntityKind.Npc || npc.Hp <= 0 || AdvanceIntermediateMission(npc)) return;
            nextMissionMenu = FFView.OptionalClass(NpcMissionTree, "npc-mission-screen");
            if (nextMissionMenu == null) { OpenNpcMissions(npc); return; }
            missionMenuNpc = npc;
            Windows.Open(GameplayWindow.NpcMissions);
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
                .Where(r => IsMissionContact(r, npc.NpcType));
            var offers = rules.Tasks.Where(r => r.GiverNpc == npc.NpcType && MissionOffered(r,rules,state));
            GameplayNpcMissionView.Bind(root, name, language, active, offers,
                task => SelectNpcMission(task, npc), () => Windows.Close());
            return root;
        }

        void SelectNpcMission(int task, WorldEntity npc)
        {
            if (disposed || interactionSuspended || missionSending || Windows.Current != GameplayWindow.NpcMissions ||
                npc != missionMenuNpc || npc.Hidden || npc.Hp <= 0) return;
            playSound?.Invoke("button");
            var rule = WorldMissionCatalog.Load().Find(task);
            if (endMission != null && CanHandInDirectly(rule, npc.NpcType, session.Snapshot))
            {
                _ = MissionCommand(() => SubmitMissionEnd(task, npc.Id));
                return;
            }
            OpenMissionReward(task, npc);
        }

        void OnNpcMissionEdge(int task, GameplayMissionEdge edge)
        {
            if (Windows.Current != GameplayWindow.NpcMissions || missionMenuNpc == null) return;
            var rule = WorldMissionCatalog.Load().Find(task);
            if (!IsMissionContact(rule, missionMenuNpc.NpcType)) return;
            if (rule.EndNpc == missionMenuNpc.NpcType && edge is (GameplayMissionEdge.Success or GameplayMissionEdge.Complete)) Windows.Close();
            else Windows.Refresh();
        }
    }

    internal static class GameplayNpcMissionView
    {
        internal static VisualElement Instantiate() => FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "npc-mission-screen");

        // Leave a gap beside a centred, multi-line greeting.
        internal static float PanelCenter(float width, float scale)
        {
            float halfPanel = 166 * scale;
            float besideSpeech = width * .5f + 158 * scale + halfPanel;
            return Mathf.Clamp(besideSpeech, width * .75f, width - halfPanel - 8 * scale);
        }

        internal static void Bind(VisualElement root, string name, string language,
            System.Collections.Generic.IEnumerable<WorldMissionDefinition> active, System.Collections.Generic.IEnumerable<WorldMissionDefinition> offers,
            System.Action<int> select, System.Action close, UnityEngine.Texture optionIcon = null)
        {
            var panel = FFView.RequireClass<VisualElement>(root, "npc-mission-panel");
            FFView.RequireClass<Label>(panel, "npc-mission-name").text = name;
            var catalog = GameplayUiCatalog.Load();
            bool russian = language == "ru";
            Populate("npc-mission-active", "npc-mission-active-heading", russian ? "Активные задания:" : "Active missions:", active);
            Populate("npc-mission-offers", "npc-mission-offer-heading", russian ? "Доступные задания:" : "Available missions:", offers);
            var closeButton = FFView.RequireClass<Button>(panel, "npc-mission-close");
            closeButton.text = russian ? "ЗАКРЫТЬ" : "CLOSE";
            var corner = FFView.RequireClass<Button>(panel, "npc-mission-corner");
            closeButton.SetEnabled(close != null);
            corner.SetEnabled(close != null);
            if (close != null)
            {
                closeButton.clicked += close;
                corner.clicked += close;
            }
            root.RegisterCallback<GeometryChangedEvent>(_ => {
                float width = root.resolvedStyle.width;
                float height = root.resolvedStyle.height;
                if (float.IsFinite(width) && width > 0 && float.IsFinite(height) && height > 0)
                {
                    float scale = RetrobutionLayout.ConversationScale(width, height);
                    panel.style.scale = new Scale(new Vector3(scale, scale, 1));
                    panel.style.left = PanelCenter(width, scale);
                }
            });

            void Populate(string listClass, string titleClass, string caption, System.Collections.Generic.IEnumerable<WorldMissionDefinition> entries)
            {
                var list = FFView.RequireClass<VisualElement>(panel,listClass);
                var heading = FFView.RequireClass<Label>(panel,titleClass);
                heading.text = caption;
                foreach (var rule in entries)
                {
                    var row = (Button)FFView.InstantiateClass("ui/views/Retrobution/MissionJournal", "npc-mission-option");
                    FFView.RequireClass<Label>(row, "npc-mission-option-title").text = catalog.Mission(rule.TaskId, language)?.Title ?? "";
                    FFView.RequireClass<Image>(row, "npc-mission-option-icon").image = optionIcon ? optionIcon : GameplayJournalView.MissionIcon(rule);
                    row.clicked += () => select(rule.TaskId);
                    list.Add(row);
                }
                heading.style.display = list.childCount == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            }
        }
    }
}

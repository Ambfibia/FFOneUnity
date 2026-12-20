using System;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class GameplayUiController
    {
        Func<int, int, Task> startMission, endMission;
        Func<int, Task> stopMission, trackMission;
        WorldEntity missionNpc;
        bool missionSending;
        bool showCompletedMissions;
        readonly System.Collections.Generic.HashSet<int> collapsedJournalCategories = new();
        int selectedMissionTask;
        float nextMissionClockRefresh;
        public Func<int, int?> MissionTimeRemaining { get; set; }
        void TickMissionClock()
        {
            if (Windows.Current != GameplayWindow.Journal || Time.unscaledTime < nextMissionClockRefresh) return;
            nextMissionClockRefresh = Time.unscaledTime + 1;
            UpdateMissionClock(Windows.View);
        }
        void UpdateMissionClock(VisualElement root)
        {
            var clock = root.Q<Label>(className: "mission-clock");
            int? seconds = showCompletedMissions || selectedMissionTask <= 0 ? null : MissionTimeRemaining?.Invoke(selectedMissionTask);
            clock.style.display = seconds.HasValue ? DisplayStyle.Flex : DisplayStyle.None;
            clock.text = seconds.HasValue ? T("Time remaining: ", "Осталось: ") + seconds.Value + T(" s", " с") : "";
        }
        void BindJournal(VisualElement root)
        {
            GameplayJournalView.Localize(root, language);
            ActionButton(root, "close", () => Windows.Close(), "button");
            ActionButton(root, "tab-active", () => SelectJournalTab(false));
            ActionButton(root, "tab-completed", () => SelectJournalTab(true));
            ActionButton(root, "help", () => OpenGuide(46), "button");
            var abandon = FFView.RequireClass<Button>(root, "ff-mission-abandon");
            abandon.text = LocalizationCatalog.Lookup("ui.mission.journal.delete", language);
            FFWidgets.AutoFit(abandon);
            abandon.clicked += AbandonSelectedMission;
        }
        void SelectJournalTab(bool completed)
        {
            if (showCompletedMissions == completed) return;
            playSound?.Invoke("tab_click01");
            showCompletedMissions = completed;
            selectedMissionTask = 0;
            FFView.Require<ScrollView>(Windows.View, "journal-list").scrollOffset = Vector2.zero;
            RefreshJournal();
        }
        public void OpenMissionReward(int task, WorldEntity npc)
        {
            showCompletedMissions = false; selectedMissionTask = task; missionNpc = npc;
            if (Windows.Current == GameplayWindow.Journal) RefreshJournal(); else Windows.Open(GameplayWindow.Journal);
        }
        public void ConfigureMissions(Func<int, int, Task> start, Func<int, int, Task> end, Func<int, Task> stop, Func<int, Task> track)
        { startMission = start; endMission = end; stopMission = stop; trackMission = track; }
        public void OpenNpcMissions(WorldEntity npc)
        {
            if (npc == null || npc.Kind != WorldEntityKind.Npc || npc.Hp <= 0) return;
            if (AdvanceIntermediateMission(npc)) return;
            showCompletedMissions = false; selectedMissionTask = 0; missionNpc = npc;
            if (Windows.Current == GameplayWindow.Journal) RefreshJournal(); else Windows.Open(GameplayWindow.Journal);
        }

        internal static bool HasNpcMissions(int npcType, WorldMissionCatalog rules, GameplayUiState state)
        {
            return state.RunningQuests.Any(q => IsMissionContact(rules.Find(q.TaskId), npcType)) ||
                rules.Tasks.Any(r => r.GiverNpc == npcType && MissionOffered(r, rules, state));
        }

        static bool IsMissionContact(WorldMissionDefinition rule, int npcType)
        {
            return rule != null && (rule.EndNpc == npcType || rule.GiverNpc == npcType);
        }

        internal static bool CanHandInDirectly(WorldMissionDefinition rule, int npcType, GameplayUiState state)
        {
            // The journal can preview a later reward. Only the current stage gates hand-in.
            if (rule == null || rule.RewardId > 0 || rule.EndNpc != npcType || npcType <= 0) return false;
            var quest = state.RunningQuests.FirstOrDefault(q => q.TaskId == rule.TaskId);
            return GameplayMissionProgression.ObjectivesReady(quest, state.QuestInventory);
        }

        async Task SubmitMissionEnd(int task, int npc)
        {
            if (!session.BeginMissionEnd(task, false)) return;
            try
            {
                await endMission(task, npc);
            }
            catch
            {
                session.CancelMissionEnd(task);
                throw;
            }
        }

        bool AdvanceIntermediateMission(WorldEntity npc)
        {
            var rules = WorldMissionCatalog.Load();
            var state = session.Snapshot;
            var continuations = state.RunningQuests.Where(q => q.TaskId > 0 &&
                GameplayMissionProgression.ObjectivesReady(q, state.QuestInventory)).Select(q => rules.Find(q.TaskId))
                .Where(r => r != null && r.Type == 1 && !r.IsFinal && r.RewardId == 0 && r.EndNpc == npc.NpcType).Take(2).ToArray();
            if (continuations.Length == 1 && endMission != null && !Windows.IsOpen)
            {
                _ = MissionCommand(() => SubmitMissionEnd(continuations[0].TaskId, npc.Id));
                return true;
            }
            return false;
        }
        void RefreshJournal()
        {
            if (Windows.Current != GameplayWindow.Journal || Windows.View == null) return;
            var root = Windows.View; var list = FFView.Require<ScrollView>(root, "journal-list"); list.Clear();
            var rules = WorldMissionCatalog.Load(); var catalog = GameplayUiCatalog.Load(); var state = session.Snapshot;
            GameplayJournalView.SetArchive(root, showCompletedMissions);
            root.RemoveFromClassList("ff-journal-root--offer");
            root.RemoveFromClassList("ff-journal-root--dialog");
            FFView.Require<VisualElement>(root, "journal-details").style.display = DisplayStyle.None;
            FFView.Require<VisualElement>(root, "journal-empty").style.display = DisplayStyle.Flex;
            root.Q<Button>(className: "mission-primary").style.display = DisplayStyle.None;
            var abandon = FFView.RequireClass<Button>(root, "ff-mission-abandon");
            abandon.style.display = DisplayStyle.None;
            if (showCompletedMissions)
            {
                var completed = rules.Tasks.Where(rule => rule.IsFinal && state.CompletedMissions.Contains(rule.MissionId)).ToLookup(rule => rule.MissionType);
                foreach (int type in new[] { 2, 1, 3 }.Concat(completed.Select(group => group.Key)).Distinct())
                {
                    var category = type == 2 ? "nano" : type == 1 ? "guide" : "world";
                    var caption = LocalizationCatalog.Lookup("ui.mission.journal.category." + category, language);
                    bool expanded = !collapsedJournalCategories.Contains(type);
                    var header = new Button { name = "journal-category-" + type, text = caption + "  " + completed[type].Count() };
                    header.AddToClassList("ff-journal-category");
                    var indicator = new VisualElement { pickingMode = PickingMode.Ignore };
                    indicator.AddToClassList("ff-journal-category-indicator");
                    indicator.EnableInClassList("ff-journal-category-indicator--expanded", expanded);
                    header.Add(indicator);
                    header.clicked += () => {
                        if (!collapsedJournalCategories.Add(type)) collapsedJournalCategories.Remove(type);
                        RefreshJournal();
                    };
                    list.Add(header);
                    if (expanded)
                        foreach (var rule in completed[type]) Add(rule, null, false, true);
                }
                return;
            }
            foreach (var quest in state.RunningQuests.Where(q => q.TaskId > 0))
            {
                var rule = rules.Find(quest.TaskId); if (rule == null || missionNpc != null && rule.EndNpc != missionNpc.NpcType && rule.GiverNpc != missionNpc.NpcType) continue;
                Add(rule, quest, false);
            }
            if (missionNpc != null)
                foreach (var rule in rules.Tasks.Where(r => r.GiverNpc == missionNpc.NpcType && MissionOffered(r, rules, state)))
                    Add(rule, null, true);

            void Add(WorldMissionDefinition rule, GameplayQuestState quest, bool offered, bool completed = false)
            {
                var content = catalog.Mission(rule.TaskId, language);
                string title = content?.Title ?? rule.TaskId.ToString();
                bool isTracked = quest != null && state.CurrentMissionId == rule.MissionId;
                Action track = quest != null && trackMission != null
                    ? () => _ = MissionCommand(() => session.SelectMissionAsync(rule.MissionId, trackMission, false)) : null;
                VisualElement missionRow = null;
                void Select() {
                    selectedMissionTask = rule.TaskId;
                    GameplayJournalView.SelectRow(root, missionRow);
                    string objectives = quest == null ? "" : GameplayMissionProgression.KillProgressText(rule, quest, language);
                    bool objectivesReady = GameplayMissionProgression.ObjectivesReady(quest, state.QuestInventory);
                    bool correctNpc = rule.EndNpc == 0 || missionNpc?.NpcType == rule.EndNpc;
                    bool canComplete = !completed && !offered && endMission != null && correctNpc && objectivesReady;
                    string description = completed ? content?.CompletionDescription : offered ? content?.OfferDescription :
                        canComplete ? content?.CompletionDescription : content?.ActiveDescription;
                    string objective = content?.Objective ?? "";
                    string text = string.IsNullOrEmpty(description) ? objective : description;
                    if (!completed && !offered && !canComplete && !string.IsNullOrEmpty(objective) && text != objective)
                        text = objective + "\n\n" + text;
                    GameplayJournalView.ShowDetails(root, rule, title, text + objectives, language, offered, completed || canComplete,
                        content?.Rewards, archived: completed);
                    GameplayJournalView.BindContact(root, rule.JournalNpc, JournalContactDistrict(rule.JournalNpc), language);
                    UpdateMissionClock(root);
                    root.Q<Button>(className: "mission-primary").style.display = DisplayStyle.None;
                    abandon.style.display = !completed && !offered && stopMission != null && rule.MissionType != 2
                        ? DisplayStyle.Flex : DisplayStyle.None;
                    if (completed) return;
                    int npc = missionNpc?.Id ?? 0;
                    if ((offered && startMission != null) || canComplete)
                    {
                        GameplayJournalView.PrimaryAction(root, offered ? T("ACCEPT MISSION", "ПРИНЯТЬ ЗАДАНИЕ") :
                            GameplayJournalView.CompletionCaption(language), () => {
                            playSound?.Invoke(offered ? "mission_accepted" : "button");
                            _ = MissionCommand(() => offered ? startMission(rule.TaskId, npc) : SubmitMissionEnd(rule.TaskId, npc));
                        }, completion: canComplete);
                    }
                }
                missionRow = GameplayJournalView.AddRow(root, title, completed ? content?.CompletedSummary ?? "" : content?.Objective ?? "",
                    () => { playSound?.Invoke("button"); Select(); }, track, isTracked, rule, language: language);
                if (selectedMissionTask == rule.TaskId) Select();
            }
        }

        void AbandonSelectedMission()
        {
            var rule = WorldMissionCatalog.Load().Find(selectedMissionTask);
            if (showCompletedMissions || rule == null || rule.MissionType == 2 || stopMission == null ||
                !session.Snapshot.RunningQuests.Any(q => q.TaskId == rule.TaskId)) return;
            playSound?.Invoke("abandon_mission");
            string title = GameplayUiCatalog.Load().Mission(rule.TaskId, language)?.Title ?? rule.TaskId.ToString();
            string kind = LocalizationCatalog.Lookup("ui.mission.type." + (rule.MissionType == 1 ? "guide" : "quest"), language);
            string name = LocalizationCatalog.Lookup("ui.mission.journal.mission_name", language).Replace("{kind}", kind).Replace("{title}", title);
            string[] lines = LocalizationCatalog.Lookup("ui.mission.delete.confirm", language).Replace("{mission}", name).Split(new[] { '\n' }, 2);
            ShowPrompt(lines[0], lines.Length > 1 ? lines[1] : name, null, _ => session.Snapshot.RunningQuests.Any(q => q.TaskId == rule.TaskId)
                ? MissionCommand(() => stopMission(rule.TaskId)) : Task.CompletedTask, null, deleteMission: true);
        }
        static bool MissionOffered(WorldMissionDefinition r, WorldMissionCatalog rules, GameplayUiState state) =>
            r.IsFirst && r.MinimumLevel <= state.Level && (r.MapNumber == 0 || r.MapNumber == state.MapNumber) &&
            (r.RequiredGuide == 0 || r.RequiredGuide == state.Guide) && !state.CompletedMissions.Contains(r.MissionId) &&
            !state.RunningQuests.Any(q => rules.Find(q.TaskId)?.MissionId == r.MissionId) &&
            r.RequiredMissions.All(id => id == 0 || state.CompletedMissions.Contains(id)) &&
            r.RequiredNanos.All(id => id == 0 || state.Nanos.Any(n => n.Id == id));

        void OnMissionError(string message)
        {
            if (message != GameplayUiSession.RewardInventoryFull)
            {
                Error?.Invoke(message);
                return;
            }
            string body = T("Free up space for the reward, then turn in the mission again.",
                "Освободите место для награды и снова сдайте задание.");
            if (prompt != null || interactionSuspended || Windows.Current != GameplayWindow.Journal)
            {
                AppendChat(ChatChannel.All, body);
                return;
            }
            ShowPrompt(T("OPEN INVENTORY?", "ОТКРЫТЬ ИНВЕНТАРЬ?"), body, null, _ =>
            {
                Windows.Open(GameplayWindow.Inventory);
                return Task.CompletedTask;
            }, null);
        }

        void TrackSelectedMission(int missionId)
        {
            // Hand-ins can complete under a modal or during another command. The transport serializes writes.
            if (!disposed && trackMission != null && session.Snapshot.CurrentMissionId == missionId)
                _ = SendMissionCommand(() => session.SelectMissionAsync(missionId, trackMission, true));
        }

        async Task MissionCommand(Func<Task> action)
        {
            if (missionSending || interactionSuspended || disposed) return;
            missionSending = true;
            try { await SendMissionCommand(action); }
            finally { missionSending = false; }
        }

        async Task SendMissionCommand(Func<Task> action)
        {
            try { await action(); }
            catch (Exception error) { if (!disposed) Error?.Invoke(error.Message); }
        }
    }
}

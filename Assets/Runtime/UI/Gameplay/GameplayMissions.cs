using System;
using System.Linq;
using System.Threading.Tasks;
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
        Func<int, int, Task> startMission, endMission;
        Func<int, Task> stopMission, trackMission;
        WorldEntity missionNpc;
        bool missionDialog;
        bool missionSending;
        bool showCompletedMissions;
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
            clock.text = seconds.HasValue ? T("ui.missions.seconds").Substitute("{seconds}", seconds.Value.ToString()) : "";
        }
        void BindJournal(VisualElement root)
        {
            GameplayJournalView.Localize(root, language);
            root.userData = new GameplayJournalView.MissionList(root, language, playSound, chatUserLevel <= ChatCommandCatalog.Developer);
            if (Windows.Current != GameplayWindow.Journal && missionNpc == null && !missionDialog)
            {
                showCompletedMissions = false;
                selectedMissionTask = 0;
            }
            ActionButton(root, "close", CloseMissionWindow, "button");
            ActionButton(root, "tab-active", () => SelectJournalTab(false));
            ActionButton(root, "tab-completed", () => SelectJournalTab(true));
            ActionButton(root, "help", () => OpenGuide(46), "button");
            var decline = FFView.RequireClass<Button>(root, "ff-tutorial-mission-decline");
            decline.text = T("ui.missions.decline");
            decline.clicked += () => {
                if (missionNpc != null) OpenNpcConversation(missionNpc);
                else Windows.Close();
            };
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
            ((GameplayJournalView.MissionList)Windows.View.userData).ChangeTab();
            RefreshJournal();
        }
        public void OpenMissionReward(int task, WorldEntity npc) => OpenMissionJournal(task, npc, true);

        void OpenMissionJournal(int task, WorldEntity npc, bool dialog)
        {
            missionDialog = dialog;
            showCompletedMissions = false;
            selectedMissionTask = task;
            missionNpc = npc;
            if (Windows.Current == GameplayWindow.Journal) RefreshJournal(); else Windows.Open(GameplayWindow.Journal);
        }
        public void ConfigureMissions(Func<int, int, Task> start, Func<int, int, Task> end, Func<int, Task> stop, Func<int, Task> track)
        { startMission = start; endMission = end; stopMission = stop; trackMission = track; }
        public void OpenNpcMissions(WorldEntity npc)
        {
            if (npc == null || npc.Kind != WorldEntityKind.Npc || npc.Hp <= 0 || npc.Hidden || !npc.Interactable) return;
            OpenMissionJournal(0, npc, false);
        }

        internal bool CanSubmitMission => !disposed && !interactionSuspended && !missionSending;

        void RefreshJournal()
        {
            if (Windows.Current != GameplayWindow.Journal || Windows.View == null) return;
            var root = Windows.View;
            var list = (GameplayJournalView.MissionList)root.userData;
            list.Clear();
            var rules = WorldMissionCatalog.Load(); var catalog = GameplayUiCatalog.Load(); var state = session.Snapshot;
            GameplayJournalView.SetArchive(root, showCompletedMissions);
            root.RemoveFromClassList("ff-journal-root--offer");
            root.RemoveFromClassList("ff-journal-root--dialog");
            FFView.Require<VisualElement>(root, "journal-details").style.display = DisplayStyle.None;
            FFView.Require<VisualElement>(root, "journal-empty").style.display = DisplayStyle.Flex;
            root.Q<Button>(className: "mission-primary").style.display = DisplayStyle.None;
            var abandon = FFView.RequireClass<Button>(root, "ff-mission-abandon");
            abandon.style.display = DisplayStyle.None;
            var decline = FFView.RequireClass<Button>(root, "ff-tutorial-mission-decline");
            decline.style.display = DisplayStyle.None;
            if (missionDialog)
            {
                // The right side lists accepted missions. The NPC's proposed task
                // belongs only in the details panel until TASK_START_SUCC.
                foreach (var active in state.RunningQuests)
                {
                    if (active.TaskId <= 0 || rules.Find(active.TaskId) is not { } entry || !list.Includes(entry)) continue;
                    var current = catalog.Mission(active.TaskId, language);
                    GameplayJournalView.AddRow(root, current?.Title ?? "", current?.Objective ?? "",
                        tracked: entry.MissionId == state.CurrentMissionId, rule: entry, destination: list.Rows(entry), language: language);
                }
                list.ShowCounts(false);
                var selected = rules.Find(selectedMissionTask);
                if (!list.Includes(selected) || selected.IsTechnical) return;
                var running = state.RunningQuests.FirstOrDefault(q => q.TaskId == selected.TaskId);
                bool offer = running == null && selected.GiverNpc == missionNpc?.NpcType && MissionRules.MissionOffered(selected, rules, state);
                if (offer || running != null) Add(selected, running, offer);
                return;
            }
            if (showCompletedMissions)
            {
                var completed = rules.Tasks.Where(rule => rule.IsFinal && list.Includes(rule) && state.CompletedMissions.Contains(rule.MissionId)).ToArray();
                if (!completed.Any(rule => rule.TaskId == selectedMissionTask))
                    selectedMissionTask = completed.FirstOrDefault()?.TaskId ?? 0;
                foreach (var rule in completed.OrderBy(rule => rule.MinimumLevel).ThenBy(rule => catalog.Mission(rule.TaskId, language)?.Title))
                    Add(rule, null, false, true);
                list.ShowCounts(true);
                return;
            }
            // SetDefaultMission prefers the tracked task. The last running task
            // still has details when the server has not selected a tracker yet.
            if (missionNpc == null && (selectedMissionTask <= 0 || !state.RunningQuests.Any(q => q.TaskId == selectedMissionTask)))
            {
                var active = state.RunningQuests.Where(q => q.TaskId > 0 && list.Includes(rules.Find(q.TaskId))).ToArray();
                selectedMissionTask = (active.FirstOrDefault(q => rules.Find(q.TaskId).MissionId == state.CurrentMissionId)
                    ?? active.LastOrDefault())?.TaskId ?? 0;
            }
            foreach (var quest in state.RunningQuests.Where(q => q.TaskId > 0))
            {
                var rule = rules.Find(quest.TaskId);
                if (!list.Includes(rule) || missionNpc != null && (rule.IsTechnical ||
                    rule.EndNpc != missionNpc.NpcType && rule.GiverNpc != missionNpc.NpcType)) continue;
                Add(rule, quest, false);
            }
            if (missionNpc != null)
                foreach (var rule in rules.Tasks.Where(r => r.GiverNpc == missionNpc.NpcType && MissionRules.MissionOffered(r, rules, state)))
                    Add(rule, null, true);
            list.ShowCounts(false);

            void Add(WorldMissionDefinition rule, GameplayQuestState quest, bool offered, bool completed = false)
            {
                var content = catalog.Mission(rule.TaskId, language);
                string title = content?.Title ?? rule.TaskId.ToString();
                bool isTracked = quest != null && state.CurrentMissionId == rule.MissionId;
                Action track = null;
                if (quest != null && trackMission != null && !rule.IsTechnical)
                    track = () =>
                    {
                        playSound?.Invoke("button");
                        if (!isTracked) TrackJournalMission(rule.MissionId);
                    };
                VisualElement missionRow = null;
                void Select() {
                    selectedMissionTask = rule.TaskId;
                    if (missionRow != null) GameplayJournalView.SelectRow(root, missionRow);
                    string objectives = quest == null ? "" : GameplayMissionProgression.KillProgressText(rule, quest, language);
                    bool canComplete = !completed && !offered && endMission != null &&
                        MissionRules.CanTurnIn(rule, missionNpc?.NpcType ?? 0, quest, state);
                    string description = completed ? content?.CompletedSummary : offered ? content?.OfferDescription :
                        canComplete ? content?.CompletionDescription : content?.ActiveDescription;
                    string objective = content?.Objective ?? "";
                    string text = string.IsNullOrEmpty(description) ? objective : description;
                    if (!completed && !offered && !canComplete && !string.IsNullOrEmpty(objective) && text != objective)
                        text = text.WithPrefix(objective + "\n\n");
                    GameplayJournalView.ShowDetails(root, rule, title, text.WithSuffix(objectives), language, offered, completed || canComplete,
                        content?.Rewards, archived: completed);
                    RefreshJournalContact();
                    UpdateMissionClock(root);
                    root.Q<Button>(className: "mission-primary").style.display = DisplayStyle.None;
                    decline.style.display = offered ? DisplayStyle.Flex : DisplayStyle.None;
                    abandon.style.display = !missionDialog && !completed && !offered && CanAbandonMission(rule)
                        ? DisplayStyle.Flex : DisplayStyle.None;
                    if (completed) return;
                    int npc = missionNpc?.Id ?? 0;
                    if ((offered && startMission != null) || canComplete)
                    {
                        GameplayJournalView.PrimaryAction(root, offered ? T("ui.missions.accept_mission") :
                            GameplayJournalView.CompletionCaption(language), () => {
                            playSound?.Invoke("button");
                            _ = MissionCommand(() => offered
                                ? AcceptMission(rule, npc, list.Caption(rule))
                                : session.SubmitMissionEndAsync(rule.TaskId, false, () => endMission(rule.TaskId, npc)));
                        }, completion: canComplete);
                    }
                    else if (!missionDialog && track != null && !isTracked)
                    {
                        GameplayJournalView.PrimaryAction(root, T("ui.missions.make_primary"), track);
                    }
                }
                if (missionDialog) { Select(); return; }
                missionRow = GameplayJournalView.AddRow(root, title, (completed ? content?.MissionSummary : null) ?? content?.Objective ?? "",
                    () => { playSound?.Invoke("button"); Select(); }, track, isTracked, rule, list.Rows(rule), language);
                if (selectedMissionTask == rule.TaskId) Select();
            }
        }

        void RefreshJournalContact()
        {
            if (Windows.Current != GameplayWindow.Journal || Windows.View == null ||
                WorldMissionCatalog.Load().Find(selectedMissionTask) is not { } rule) return;
            int npc = rule.JournalNpc;
            GameplayJournalView.BindContact(Windows.View, npc, JournalContactDistrict(npc), language);
            // Server-only spawns may have no authored waypoint before the map has ever been opened.
            if (npc > 0 && missionNpc?.NpcType != npc && serverPlacements == null && !mapSnapshotStarted)
                _ = RequestMapPresence();
        }

        bool CanAbandonMission(WorldMissionDefinition rule) =>
            !showCompletedMissions && stopMission != null &&
            MissionRules.CanAbandon(rule, session.Snapshot, ChatCommandCatalog.HasAdminAccess(chatUserLevel));

        void AbandonSelectedMission()
        {
            var rule = WorldMissionCatalog.Load().Find(selectedMissionTask);
            if (!CanAbandonMission(rule)) return;
            playSound?.Invoke("abandon_mission");
            string title = GameplayUiCatalog.Load().Mission(rule.TaskId, language)?.Title ?? rule.TaskId.ToString();
            string kind = T(rule.MissionType switch
            {
                WorldMissionDefinition.Guide => "ui.mission.type.guide",
                WorldMissionDefinition.Nano => "ui.mission.type.nano",
                _ => "ui.mission.type.quest"
            });
            string name = LocalizationCatalog.Lookup("ui.mission.journal.mission_name", language).Substitute("{kind}", kind).Substitute("{title}", title);
            string message = T("ui.mission.delete.confirm").Substitute("{mission}", name);
            ShowPrompt(message.MessagePart(0), message.MessagePart(1, name), null, _ => CanAbandonMission(rule)
                ? MissionCommand(() => stopMission(rule.TaskId)) : Task.CompletedTask, null, deleteMission: true);
        }
        Task AcceptMission(WorldMissionDefinition rule, int npc, string category)
        {
            // The journal can change while the player is reading the offer.
            var rules = WorldMissionCatalog.Load();
            var state = session.Snapshot;
            if (!MissionRules.MissionOffered(rule, rules, state)) return Task.CompletedTask;
            if (MissionRules.FullCategory(rule, rules, state) is not int limit)
                return startMission(rule.TaskId, npc);

            string message = T("ui.mission.accept.category_full").Substitute("{category}", category)
                .Substitute("{capacity}", limit.ToString());
            ShowPrompt(T("ui.journal.caption.mission_journal"), message, null,
                _ => Task.CompletedTask, null, acknowledgementOnly: true);
            return Task.CompletedTask;
        }

        void OnMissionError(string message)
        {
            if (message != GameplayUiSession.RewardInventoryFull)
            {
                Error?.Invoke(message);
                return;
            }
            var body = ChatLine.Localized("ui.hud.chat.reward.inventory_full");
            if (prompt != null || interactionSuspended || Windows.Current != GameplayWindow.Journal)
            {
                AppendChat(ChatChannel.All, body);
                RefreshChat(chatView);
                return;
            }
            ShowPrompt(T("ui.missions.open_inventory"), body.Resolve(language), null, _ =>
            {
                Windows.Open(GameplayWindow.Inventory);
                return Task.CompletedTask;
            }, null);
        }

        void TrackJournalMission(int missionId)
        {
            if (missionId > 0 && trackMission != null)
                _ = MissionCommand(() => session.SelectMissionAsync(missionId, trackMission, false));
        }

        void TrackSelectedMission(int missionId)
        {
            // Hand-ins can complete under a modal or during another command. The transport serializes writes.
            if (!disposed && trackMission != null && session.Snapshot.CurrentMissionId == missionId)
                _ = SendMissionCommand(() => session.SelectMissionAsync(missionId, trackMission, true));
        }

        async Task MissionCommand(Func<Task> action)
        {
            if (!CanSubmitMission) return;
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

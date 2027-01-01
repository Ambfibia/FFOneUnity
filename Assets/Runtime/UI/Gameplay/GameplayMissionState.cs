using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;

namespace FFOne.UI
{
    public sealed class GameplayMissionCompletion
    {
        public int Task, Npc, Escort;
        public bool RequiresRewardConfirmation;
    }

    public sealed partial class GameplayUiState
    {
        public int Guide { get; private set; }
        public int GuideCount { get; private set; }
        public IReadOnlyList<int> CompletedMissions { get; private set; } = Array.Empty<int>();

        internal bool MissionDataChanged(GameplayUiState previous)
        {
            if (!ReferenceEquals(RunningQuests, previous.RunningQuests) ||
                !ReferenceEquals(CompletedMissions, previous.CompletedMissions) ||
                Level != previous.Level || Guide != previous.Guide || MapNumber != previous.MapNumber) return true;
            // Ordinary loot copies the quest bag. Nano stamina ticks also replace the
            // bank, but only Nano ownership affects which missions can be offered.
            if (!ReferenceEquals(QuestInventory, previous.QuestInventory) &&
                !QuestInventory.SequenceEqual(previous.QuestInventory)) return true;
            if (ReferenceEquals(Nanos, previous.Nanos)) return false;
            if (Nanos.Count != previous.Nanos.Count) return true;
            for (int i = 0; i < Nanos.Count; i++)
                if (Nanos[i].Id != previous.Nanos[i].Id) return true;
            return false;
        }

        internal GameplayUiState WithMissionFlags(byte[] load)
        {
            var next = (GameplayUiState)MemberwiseClone(); var completed = new List<int>();
            for (int i = 0; i < 2048; i++) if ((load[1712 + i / 8] & (1 << (i % 8))) != 0) completed.Add(i + 1);
            next.CompletedMissions = completed.AsReadOnly(); next.Guide = Protocol0104.Read16(load, 86);
            next.GuideCount = Protocol0104.Read16(load, 88); return next;
        }
        internal GameplayUiState WithMentor(int mentor, int count, int fusionMatter)
        {
            var next = (GameplayUiState)MemberwiseClone();
            next.Guide = mentor; next.GuideCount = count; next.FusionMatter = fusionMatter;
            return next;
        }
        // An empty journal after a hand-in differs from a server selection of zero.
        internal bool ResumeMissionTracking { get; private set; }
        internal GameplayUiState WithQuests(IEnumerable<GameplayQuestState> quests, int? tracked = null, int? completed = null,
            bool resumeTracking = false, int? started = null)
        {
            var next = (GameplayUiState)MemberwiseClone(); next.RunningQuests = Array.AsReadOnly(quests.ToArray());
            if (tracked.HasValue)
            {
                next.CurrentMissionId = tracked.Value;
                next.ResumeMissionTracking = resumeTracking;
            }
            // An acknowledged administrative restart returns a completed mission to the active journal.
            if (started.HasValue && CompletedMissions.Contains(started.Value))
                next.CompletedMissions = Array.AsReadOnly(CompletedMissions.Where(id => id != started.Value).ToArray());
            if (completed > 0) next.CompletedMissions = Array.AsReadOnly(CompletedMissions.Concat(new[] { completed.Value }).Distinct().ToArray());
            return next;
        }
        internal GameplayUiState WithLevel(int level, GameplayLevelLimits? limits)
        {
            var next = (GameplayUiState)MemberwiseClone();
            next.Level = level;
            next.MaxHp = limits?.MaxHp;
            next.MaxFusionMatter = limits?.MaxFusionMatter;
            return next;
        }

        internal GameplayUiState WithNanoCreation(byte[] p, GameplayLevelLimits? limits)
        {
            var nano = GameplayUiSession.LiveNano(p, 20); int level = Protocol0104.Read16(p, 26), fm = ProtocolGameplay.I(p, 0), slot = ProtocolGameplay.I(p, 4);
            if (!nano.IsOwned || level <= 0 || fm < 0 || slot < -1 || slot >= QuestInventory.Count) throw new ProtocolException("Invalid Nano acquisition post-state.");
            var next = WithNanos(new[] { nano }).WithLevel(level, limits);
            next.FusionMatter = fm;
            if (slot >= 0)
            {
                var quest = QuestInventory.ToArray();
                quest[slot] = new GameplayItemState(slot, Protocol0104.Read16(p, 8), Protocol0104.Read16(p, 10), ProtocolGameplay.I(p, 12), ProtocolGameplay.I(p, 16));
                next.QuestInventory = Array.AsReadOnly(quest);
            }
            return next;
        }
        internal GameplayUiState WithoutItem(int location, int slot)
        {
            var next = (GameplayUiState)MemberwiseClone();
            var target = (location == 0 ? Equipment : location == 1 ? Inventory : location == 2 ? QuestInventory : null)?.ToArray();
            if (target == null || slot < 0 || slot >= target.Length) throw new ProtocolException("Invalid deleted item slot.");
            target[slot] = new GameplayItemState(slot, 0, 0, 0, 0);
            if (location == 0) next.Equipment = Array.AsReadOnly(target);
            else if (location == 1) next.Inventory = Array.AsReadOnly(target);
            else next.QuestInventory = Array.AsReadOnly(target);
            return next;
        }
    }

    public sealed partial class GameplayUiSession
    {
        internal void ConfirmMentor(int mentor, int count, int fusionMatter) => Publish(Snapshot.WithMentor(mentor, count, fusionMatter));
        readonly Dictionary<int, int> completionBranches = new();
        readonly List<int> pendingMissionSelections = new();

        bool MissionIsRunning(int id) => id > 0 && Snapshot.RunningQuests.Any(
            quest => quest.TaskId > 0 && MissionDefinition(quest.TaskId)?.MissionId == id);

        internal GameplayQuestState TrackedQuest()
        {
            var state = Snapshot;
            if (state.CurrentMissionId <= 0) return null;
            for (int i = 0; i < state.RunningQuests.Count; i++)
            {
                var quest = state.RunningQuests[i];
                if (quest.TaskId > 0 && MissionDefinition(quest.TaskId)?.MissionId == state.CurrentMissionId)
                    return quest;
            }
            return null;
        }

        internal int NextJournalMission()
        {
            // The journal puts Nano before Guide, then follows XDT category order.
            var missions = Snapshot.RunningQuests.Where(q => q.TaskId > 0)
                .Select(q => MissionDefinition(q.TaskId))
                .Where(rule => rule?.MissionId > 0 && !rule.IsTechnical)
                .OrderBy(rule => rule.MissionType == WorldMissionDefinition.Nano ? 0 : rule.MissionType)
                .Select(rule => rule.MissionId).ToList();
            if (missions.Count == 0) return 0;
            // Repeated presses can arrive before the first SET reply.
            int current = pendingMissionSelections.Count > 0 ? pendingMissionSelections[^1] : Snapshot.CurrentMissionId;
            int next = missions[(missions.IndexOf(current) + 1) % missions.Count];
            return next == current ? 0 : next;
        }

        internal async Task SelectMissionAsync(int missionId, Func<int, Task> send, bool automatic)
        {
            // A manual selection can be on the wire when a hand-in selects a fallback.
            if (automatic && pendingMissionSelections.Count != 0 && MissionIsRunning(pendingMissionSelections[^1])) return;
            pendingMissionSelections.Add(missionId);
            try { await send(missionId); }
            catch
            {
                pendingMissionSelections.Remove(missionId);
                throw;
            }
        }

        void ApplyMissionSelection(int missionId)
        {
            // Replies are ordered on the shard connection. A zero reply to SET means rejection.
            if (pendingMissionSelections.Count > 0)
            {
                pendingMissionSelections.RemoveAt(0);
                if (missionId == 0 || pendingMissionSelections.Count > 0) return;
            }
            if (missionId != 0 && !MissionIsRunning(missionId)) return;
            Publish(Snapshot.WithQuests(Snapshot.RunningQuests, missionId));
        }
        // Manual and proximity completion can race. Keep ownership until the shard replies.
        readonly Dictionary<int, bool> pendingMissionEnds = new();
        public Func<int, WorldMissionDefinition> MissionDefinition { get; set; } = id => WorldMissionCatalog.Load().Find(id);
        // The second argument identifies the successful predecessor. Failure paths have none.
        public event Action<int, WorldMissionDefinition> FollowUpTask;
        public event Action<int, GameplayMissionEdge> MissionEdge;
        internal event Action<int> AutomaticMissionSelection;
        public event Action<int, int> MissionRejected;
        internal const string RewardInventoryFull = "Not enough inventory space for the mission reward.";
        public event Action<string> ServerError;
        public bool BeginAutomaticMissionEnd(int task) => BeginMissionEnd(task, true);
        internal bool BeginMissionEnd(int task, bool automatic) => task > 0 &&
            Snapshot.RunningQuests.Any(q => q.TaskId == task) && pendingMissionEnds.TryAdd(task, automatic);
        internal void CancelMissionEnd(int task) => pendingMissionEnds.Remove(task);

        internal async Task SubmitMissionEndAsync(int task, bool automatic, Func<Task> send)
        {
            if (!BeginMissionEnd(task, automatic)) return;
            try
            {
                await send();
            }
            catch
            {
                CancelMissionEnd(task);
                throw;
            }
        }

        void PublishTaskRemoval(IEnumerable<GameplayQuestState> remaining, WorldMissionDefinition removed,
            bool completed = false, bool continues = false)
        {
            int? tracked = null;
            // The shard tracks a slot and sends no selection update when the journal contracts.
            // Keep the chosen mission across the gap between END and its next START.
            if (!continues && removed?.MissionId > 0 && removed.MissionId == Snapshot.CurrentMissionId)
            {
                remaining = remaining.ToArray();
                tracked = remaining.Where(q => q.TaskId > 0).Select(q => MissionDefinition(q.TaskId))
                    .Where(rule => rule?.MissionId > 0 && !rule.IsTechnical)
                    .OrderByDescending(rule => rule.MissionType == removed.MissionType)
                    .FirstOrDefault()?.MissionId ?? 0;
            }
            Publish(Snapshot.WithQuests(remaining, tracked, completed ? removed.MissionId : null, resumeTracking: tracked == 0));
            if (tracked > 0)
                AutomaticMissionSelection?.Invoke(tracked.Value);
            else if (!continues && removed?.MissionType == 3 && Snapshot.CurrentMissionId > 0)
            {
                // World slots compact after a removal. The selected ID can stay the same while its server slot changes.
                var selected = Snapshot.RunningQuests.Where(q => q.TaskId > 0).Select(q => MissionDefinition(q.TaskId))
                    .FirstOrDefault(rule => rule?.MissionId == Snapshot.CurrentMissionId);
                if (selected?.MissionType == 3) AutomaticMissionSelection?.Invoke(selected.MissionId);
            }
        }

        // Pages immediately follow PC_LOAD. Restore progress silently before branch replies arrive.
        const uint MissionPage = 0x31000148;

        GameplayUiState ReadMissionPage(GameplayUiState state, byte[] payload)
        {
            if (payload.Length < 8) throw new ProtocolException("Truncated mission page.");
            int offset = ProtocolGameplay.I(payload, 0), count = ProtocolGameplay.I(payload, 4);
            if (offset < 9 || offset != state.RunningQuests.Count || count is < 1 or > 64 || offset + count > 2048 + 6)
                throw new ProtocolException("Invalid mission page range.");
            Protocol0104.RequireSize(payload, 8 + count * 52);
            var quests = state.RunningQuests.ToList();
            var active = new HashSet<int>(quests.Where(q => q.TaskId > 0).Select(q => RequireMission(q.TaskId).MissionId));
            for (int i = 0; i < count; i++)
            {
                var quest = ReadQuest(payload, 8 + i * 52, offset + i);
                var rule = RequireMission(quest.TaskId);
                if (!active.Add(rule.MissionId) || quest.RemainingKillCounts.Any(n => n < 0) || quest.NeededItemCounts.Any(n => n < 0))
                    throw new ProtocolException("Invalid mission page row.");
                quests.Add(quest);
            }
            return state.WithQuests(quests);
        }

        bool ApplyMissionFrame(ProtocolFrame frame)
        {
            var p = frame.Payload;
            switch (frame.PacketType)
            {
                case MissionPage:
                    Publish(ReadMissionPage(Snapshot, p));
                    return true;
                case 0x310000de: // MISSION_COMPLETE_SUCC carries a mission ID, without a task hand-in.
                    Protocol0104.RequireSize(p, 4);
                    int mission = ProtocolGameplay.I(p, 0);
                    if (mission < 1 || mission > 2048) throw new ProtocolException("Invalid completed mission ID.");
                    Publish(Snapshot.WithQuests(Snapshot.RunningQuests, completed: mission));
                    return true;
                case 0x3100001c: // TASK_START_SUCC
                    Protocol0104.RequireSize(p, 8); int task = ProtocolGameplay.I(p, 0); var start = RequireMission(task);
                    var quests = Snapshot.RunningQuests.Where(q => q.TaskId > 0 && MissionDefinition(q.TaskId)?.MissionId != start.MissionId).ToList();
                    var occupied = new HashSet<int>(quests.Select(q => q.Slot));
                    int slot = 0;
                    while (occupied.Contains(slot)) slot++;
                    quests.Add(new GameplayQuestState(slot, task, start.KillTypes, start.KillCounts, start.ItemIds, start.ItemCounts, ProtocolGameplay.I(p, 4)));
                    bool resume = !start.IsTechnical && (Snapshot.ResumeMissionTracking ||
                        Snapshot.CurrentMissionId != start.MissionId && !Snapshot.RunningQuests.Any(q =>
                            q.TaskId > 0 && MissionDefinition(q.TaskId) is { IsTechnical: false }));
                    Publish(Snapshot.WithQuests(quests, resume ? start.MissionId : null, started: start.MissionId));
                    if (resume) AutomaticMissionSelection?.Invoke(start.MissionId);
                    MissionEdge?.Invoke(task, GameplayMissionEdge.Start); return true;
                case 0x3100013f: // NativeCompletionBranch, supported by the current RustyFusion checkout
                    Protocol0104.RequireSize(p, 16); int branchTask = ProtocolGameplay.I(p, 0), next = ProtocolGameplay.I(p, 12);
                    RequireMission(branchTask); if (next < 0) throw new ProtocolException("Invalid mission completion branch.");
                    completionBranches[branchTask] = next; return true;
                case 0x3100001e: // TASK_END_SUCC
                    Protocol0104.RequireSize(p, 4); int ended = ProtocolGameplay.I(p, 0); var definition = RequireMission(ended);
                    bool branched = completionBranches.Remove(ended, out var branch);
                    int outgoing = branched ? branch : definition.NextTask;
                    // RustyFusion commits the mission only when its accepted
                    // completion has no outgoing task. Serialized row order is
                    // not authoritative for nonnumeric chains (842: 5233 -> 5229).
                    bool final = outgoing == 0;
                    pendingMissionEnds.Remove(ended);
                    PublishTaskRemoval(Snapshot.RunningQuests.Where(q => q.TaskId > 0 && MissionDefinition(q.TaskId)?.MissionId != definition.MissionId),
                        definition, completed: final, continues: !final);
                    MissionEdge?.Invoke(ended, final ? GameplayMissionEdge.Complete : GameplayMissionEdge.Success);
                    if (outgoing > 0 && MissionDefinition(outgoing) != null) FollowUpTask?.Invoke(outgoing, definition);
                    return true;
                case 0x3100002d: // TASK_STOP_SUCC
                    Protocol0104.RequireSize(p, 4); int stopped = ProtocolGameplay.I(p, 0);
                    pendingMissionEnds.Remove(stopped);
                    PublishTaskRemoval(Snapshot.RunningQuests.Where(q => q.TaskId != stopped), MissionDefinition(stopped));
                    return true;
                case 0x31000034: // KILL_QUEST_NPCS_SUCC carries a TYPE, not a live NPC ID
                    Protocol0104.RequireSize(p, 4); int type = ProtocolGameplay.I(p, 0);
                    Publish(Snapshot.WithQuests(Snapshot.RunningQuests.Select(q => {
                        var remaining = q.RemainingKillCounts.ToArray();
                        for (int i = 0; i < 3; i++) if (q.KillNpcIds[i] == type && remaining[i] > 0) remaining[i]--;
                        return new GameplayQuestState(q.Slot, q.TaskId, q.KillNpcIds.ToArray(), remaining, q.NeededItemIds.ToArray(), q.NeededItemCounts.ToArray(), q.GrantedTimeSeconds);
                    }))); return true;
                case 0x310000ef:
                    Protocol0104.RequireSize(p, 4);
                    ApplyMissionSelection(ProtocolGameplay.I(p, 0));
                    return true;
                case 0x3100001f: // TASK_END_FAIL: terminal failures commit their authored failure edge.
                    Protocol0104.RequireSize(p, 8);
                    int failed = ProtocolGameplay.I(p, 0), reason = ProtocolGameplay.I(p, 4);
                    var failedDefinition = RequireMission(failed);
                    pendingMissionEnds.Remove(failed, out bool automatic);
                    MissionRejected?.Invoke(failed, reason);
                    // NotComplete (0) and InventoryFull (13) reject only the command.
                    // InstanceLeft (12) is emitted by RustyFusion's mission tick after
                    // fail_task(), and its successor must pass normal TASK_START gates.
                    bool terminal = reason == 1 || reason == 11 || reason == 12;
                    if (terminal &&
                        Snapshot.RunningQuests.Any(q => q.TaskId == failed))
                    {
                        bool hasBranch = completionBranches.Remove(failed, out int retry);
                        int failureTask = reason == 11 && failedDefinition.EscortNpc > 0 && hasBranch
                            ? retry : failedDefinition.FailureTask;
                        var successor = failureTask > 0 ? MissionDefinition(failureTask) : null;
                        PublishTaskRemoval(Snapshot.RunningQuests.Where(q => q.TaskId != failed), failedDefinition,
                            continues: successor != null);
                        MissionEdge?.Invoke(failed, GameplayMissionEdge.Failure);
                        // Source-owned dangling IDs fail closed; no guessed stage.
                        if (successor != null) FollowUpTask?.Invoke(successor.TaskId, null);
                        return true;
                    }
                    // Repeated tick notifications can arrive before TASK_START_SUCC.
                    if (terminal) return true;
                    if (automatic && reason == 0) return true;
                    ServerError?.Invoke(reason == 13 ? RewardInventoryFull : $"Task {failed} rejected: {reason}");
                    return true;
                case 0x3100001d:
                    Protocol0104.RequireSize(p, 8); ServerError?.Invoke($"Task {ProtocolGameplay.I(p, 0)} rejected: {ProtocolGameplay.I(p, 4)}"); return true;
                case 0x3100002e:
                    Protocol0104.RequireSize(p, 4); ServerError?.Invoke("Task cancellation rejected: " + ProtocolGameplay.I(p, 0)); return true;
                default: return false;
            }
        }
        WorldMissionDefinition RequireMission(int task) => MissionDefinition(task) ?? throw new ProtocolException("Unknown server task: " + task);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using UnityEngine;

namespace FFOne.Gameplay
{
    /// <summary>Local mission decisions. The shard confirms each change to the journal.</summary>
    internal static class MissionRules
    {
        internal static bool MeetsMissionRequirements(WorldMissionDefinition rule, WorldMissionCatalog rules, GameplayUiState state) =>
            rule.IsFirst && rule.MinimumLevel <= state.Level && (rule.MapNumber == 0 || rule.MapNumber == state.MapNumber) &&
            (rule.RequiredGuide == 0 || rule.RequiredGuide == state.Guide) && !state.CompletedMissions.Contains(rule.MissionId) &&
            !state.RunningQuests.Any(q => rules.Find(q.TaskId)?.MissionId == rule.MissionId) &&
            rule.RequiredMissions.All(id => id == 0 || state.CompletedMissions.Contains(id)) &&
            rule.RequiredNanos.All(id => id == 0 || state.Nanos.Any(n => n.Id == id));

        internal static bool MissionOffered(WorldMissionDefinition rule, WorldMissionCatalog rules, GameplayUiState state) =>
            !rule.IsTechnical && MeetsMissionRequirements(rule, rules, state);

        internal static int? FullCategory(WorldMissionDefinition rule, WorldMissionCatalog rules, GameplayUiState state)
        {
            if (WorldMissionDefinition.Capacity(rule.MissionType) is not int limit) return null;
            int count = state.RunningQuests.Count(q => rules.Find(q.TaskId)?.MissionType == rule.MissionType);
            return count >= limit ? limit : null;
        }

        internal static bool CanAbandon(WorldMissionDefinition rule, GameplayUiState state, bool administrator = false) =>
            rule != null && (rule.MissionType != WorldMissionDefinition.Nano || administrator) &&
            state.RunningQuests.Any(q => q.TaskId == rule.TaskId);

        internal static bool CanTurnIn(WorldMissionDefinition rule, int npcType, GameplayQuestState quest, GameplayUiState state)
        {
            // A kill or loot stage may be ready for a frame before automatic TASK_END.
            if (rule == null || rule.IsTechnical || quest?.TaskId != rule.TaskId) return false;
            if (rule.EndNpc > 0 ? npcType != rule.EndNpc : rule.NextTask != 0) return false;
            return ObjectivesReady(quest, state.QuestInventory);
        }

        internal static bool HasReadyMission(int npcType, WorldMissionCatalog rules, GameplayUiState state) =>
            state.RunningQuests.Any(q => IsMissionContact(rules.Find(q.TaskId), npcType) &&
                ObjectivesReady(q, state.QuestInventory)) ||
            rules.OffersForNpc(npcType).Any(r => MissionOffered(r, rules, state));

        internal static bool HasNpcMissions(int npcType, WorldMissionCatalog rules, GameplayUiState state)
        {
            return state.RunningQuests.Any(q => IsMissionContact(rules.Find(q.TaskId), npcType)) ||
                rules.OffersForNpc(npcType).Any(r => MissionOffered(r, rules, state));
        }

        internal static bool CanInteractWithMissionMarker(int npcType, WorldMissionCatalog rules, GameplayUiState state)
        {
            // Invisible props can also be technical mission triggers. They need no dialogue row.
            foreach (var quest in state.RunningQuests)
                if (CanInteractWithMarker(rules.Find(quest.TaskId), npcType)) return true;
            foreach (var rule in rules.OffersForNpc(npcType))
                if (MeetsMissionRequirements(rule, rules, state))
                    return true;
            return false;
        }

        internal static bool IsMissionContact(WorldMissionDefinition rule, int npcType)
        {
            // Retrobution matches active tasks against the NPC's termination list.
            return npcType > 0 && rule != null && !rule.IsTechnical && rule.EndNpc == npcType;
        }

        internal static bool CanHandInDirectly(WorldMissionDefinition rule, int npcType, GameplayUiState state)
        {
            // The journal can preview a later reward. Only the current stage gates hand-in.
            if (rule == null || rule.EndNpc != npcType || npcType <= 0) return false;
            if (rule.RewardId > 0 || rule.NextTask == 0 && rule.GrantedNanoId > 0) return false;
            var quest = state.RunningQuests.FirstOrDefault(q => q.TaskId == rule.TaskId);
            return ObjectivesReady(quest, state.QuestInventory);
        }

        internal static bool CanEndTechnicalAt(WorldMissionDefinition task, int npcType)
        {
            // Self-completing stages use the giver, including a resumed or chained active stage.
            return npcType > 0 && task?.IsTechnical == true && task.Type is not (2 or 6) &&
                (task.Type == 7 ? task.GiverNpc : task.EndNpc) == npcType;
        }

        internal static bool CanInteractWithMarker(WorldMissionDefinition task, int npcType)
        {
            if (task?.IsTechnical == true) return CanEndTechnicalAt(task, npcType);
            // Talk and delivery can target a world prop. Proximity and kill markers must not intercept aim.
            return npcType > 0 && task is { Type: 1 or 3 or 4 } && task.EndNpc == npcType;
        }

        internal static bool ArrivedAtMissionMap(WorldMissionDefinition rule, WorldMissionCatalog catalog, int map)
        {
            // Several doors share an arrival NPC across different instances.
            if (rule is not { Type: 2, MapNumber: 0 }) return true;
            int destination = catalog.Find(rule.NextTask)?.MapNumber ?? 0;
            return destination == 0 || destination == map;
        }

        internal static float FollowUpEscortRange(WorldMissionDefinition next, WorldMissionDefinition completed)
        {
            // RustyFusion accepts the trigger radius only for an outgoing GotoLocation success.
            return next.EscortNpc > 0 && next.GiverNpc == 0 && completed?.Type == 2 && completed.NextTask == next.TaskId
                ? 16f : 8f;
        }

        internal static bool ObjectivesReady(GameplayQuestState quest, IReadOnlyList<GameplayItemState> inventory)
        {
            if (quest == null) return false;
            for (int i = 0; i < quest.RemainingKillCounts.Count; i++)
                if (quest.RemainingKillCounts[i] > 0) return false;
            for (int i = 0; i < quest.NeededItemIds.Count; i++)
            {
                int id = quest.NeededItemIds[i], remaining = quest.NeededItemCounts[i];
                if (id <= 0) continue;
                for (int slot = 0; slot < inventory.Count && remaining > 0; slot++)
                    if (inventory[slot].ItemId == id) remaining -= inventory[slot].Quantity;
                if (remaining > 0) return false;
            }
            return true;
        }

        internal static GameplayMissionCompletion Automatic(WorldMissionDefinition rule, GameplayQuestState quest,
            IReadOnlyList<GameplayItemState> inventory, Vector3 player, IEnumerable<WorldEntity> entities, Func<int, int> sightRange)
        {
            if (rule == null || quest == null || quest.TaskId != rule.TaskId || !ObjectivesReady(quest, inventory)) return null;
            if (rule.IsTechnical && rule.Type == 7) return null;
            WorldEntity target = null, escort = null;
            float range = 0;
            if (rule.EndNpc > 0)
            {
                if (rule.Type != 2 && rule.Type != 6) return null;
                range = Math.Min(1600, sightRange(rule.EndNpc)) / 100f;
                if (range <= 0) return null;
            }
            else if (!rule.IsTechnical && !(rule.KillCounts?.Any(count => count > 0) == true || rule.ItemCounts?.Any(count => count > 0) == true)) return null;
            // Proximity checks run repeatedly. Find both actors without sorting or copying the interest set.
            if (rule.EndNpc > 0 || rule.EscortNpc > 0)
            {
                foreach (var npc in entities)
                {
                    if (npc.Kind != WorldEntityKind.Npc || npc.Hp <= 0 || npc.Hidden) continue;
                    if (rule.EscortNpc > 0 && npc.NpcType == rule.EscortNpc && escort == null) escort = npc;
                    if (npc.NpcType != rule.EndNpc) continue;
                    float distance = Vector3.Distance(player, Position(npc));
                    if (distance < range)
                    {
                        target = npc;
                        range = distance;
                    }
                }
            }
            if (rule.EndNpc > 0 && target == null || rule.EscortNpc > 0 && escort == null) return null;
            if (escort != null && target != null && Vector3.Distance(Position(escort), Position(target)) >= 5) return null;
            return new GameplayMissionCompletion
            {
                Task = rule.TaskId, Npc = target?.Id ?? 0, Escort = escort?.Id ?? 0,
                RequiresRewardConfirmation = rule.RewardId > 0 && !rule.IsTechnical
            };
        }

        static Vector3 Position(WorldEntity npc) => WorldCoordinates.FromServer(npc.X, npc.Y, npc.Z);
    }
}

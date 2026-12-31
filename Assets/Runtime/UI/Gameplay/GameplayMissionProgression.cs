using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.World;
using UnityEngine;

namespace FFOne.UI
{
    public sealed class GameplayMissionCompletion
    {
        public int Task, Npc, Escort;
        public bool RequiresRewardConfirmation;
    }

    /// <summary>Client completion intent. Normal TASK_END remains the authority for every gate.</summary>
    public static class GameplayMissionProgression
    {
        internal const int WaypointEffect = 668;
        internal const int NanoTimeEffect = 710;
        internal const float WaypointScale = 2;

        internal static string CompletionSound(bool final) => final ? "mission_completed" : "task_completed";

        internal static bool SameMissionSpeaker(WorldNpcDefinition source, WorldNpcDefinition actor)
        {
            if (source == null || actor == null) return false;
            if (source.Type == actor.Type) return true;
            // The instance can use another NPC type for the same voiced character.
            // A shared voice or a shared mesh on its own is not an identity.
            return source.Team == 1 && actor.Team == 1 && source.HnpcAppearance < 0 && actor.HnpcAppearance < 0 &&
                !string.IsNullOrEmpty(source.Model) && source.Model == actor.Model &&
                !string.IsNullOrWhiteSpace(source.VoiceOwner) && source.VoiceOwner == actor.VoiceOwner &&
                !string.IsNullOrWhiteSpace(source.Name) && source.Name == actor.Name;
        }

        internal static bool InSpeechRange(NetworkEntityView actor, Vector3 player)
        {
            if (!actor || !actor.isActiveAndEnabled || !actor.IsNpc || actor.Entity.Hidden ||
                actor.Entity.Hp <= 0 || actor.Definition?.HiddenMarker == true) return false;
            // GetNearList receives a Unity distance directly, unlike the server's sight range.
            float range = 5000f + Mathf.Max(actor.Definition?.Radius ?? 0, (actor.Definition?.Height ?? 0) * .5f);
            return (actor.transform.position - player).sqrMagnitude < range * range;
        }

        internal static WorldMissionDialogue Dialogue(WorldMissionDefinition task, GameplayMissionEdge edge) => edge switch
        {
            GameplayMissionEdge.Start => task?.StartDialogue,
            GameplayMissionEdge.Success or GameplayMissionEdge.Complete => task?.SuccessDialogue,
            GameplayMissionEdge.Failure => task?.FailureDialogue,
            _ => null
        };

        // SetBubbleChat takes the voice from the task contact, independently of both text senders.
        internal static (int npc, string cue) MissionVoice(WorldMissionDefinition task, GameplayMissionEdge edge) => edge switch
        {
            GameplayMissionEdge.Start => (task.GiverNpc, task.Type == 6 ? "Laugh" : "GoodLuck"),
            GameplayMissionEdge.Complete => (task.EndNpc, "NiceJob"),
            _ => default
        };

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

        internal static string TrackerText(GameplayMissionPresentation mission, string language,
            GameplayQuestState quest = null, IReadOnlyList<GameplayItemState> inventory = null, int? remainingSeconds = null)
        {
            if (mission == null) return "";
            var rule = WorldMissionCatalog.Load().Find(mission.TaskId);
            if (rule == null) return mission.Objective;
            string text = "";
            if (rule.GrantTimer > 0 && remainingSeconds.HasValue)
            {
                string label = LocalizationCatalog.Lookup("ui.hud.current_objective.remaining_time", language);
                text += $"\n{label}: {remainingSeconds.Value}";
            }
            text += KillProgressText(rule, quest, language);
            for (int i = 0; i < rule.ItemIds.Length; i++)
            {
                int id = rule.ItemIds[i], total = rule.ItemCounts[i];
                if (id <= 0 || total <= 0) continue;
                int collected = inventory?.Where(item => item.ItemType == 8 && item.ItemId == id).Sum(item => item.Quantity) ?? 0;
                string name = GameplayUiCatalog.Load().Item(8, id, language)?.Name;
                text += $"\n{name}: {Mathf.Clamp(collected, 0, total)}/{total}";
            }
            return mission.Objective.WithSuffix(text);
        }

        internal static string KillProgressText(WorldMissionDefinition rule, GameplayQuestState quest, string language)
        {
            string text = "";
            for (int i = 0; i < rule.KillCounts.Length; i++)
            {
                int type = rule.KillTypes[i], total = rule.KillCounts[i];
                if (type <= 0 || total <= 0) continue;
                // At login the shard enumerates a map of NPC types, independently of XDT order.
                int remaining = total;
                if (quest != null)
                {
                    for (int slot = 0; slot < quest.KillNpcIds.Count; slot++)
                    {
                        if (quest.KillNpcIds[slot] != type) continue;
                        remaining = quest.RemainingKillCounts[slot];
                        break;
                    }
                }
                string key = "content.npc." + type + ".name";
                string name = LocalizationCatalog.Lookup(key, language);
                if (name == key) name = WorldNpcCatalog.Load().Find(type)?.Name ?? type.ToString();
                text += $"\n{name}: {Mathf.Clamp(total - remaining, 0, total)}/{total}";
            }
            return text;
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

        public static bool ObjectivesReady(GameplayQuestState quest, IReadOnlyList<GameplayItemState> inventory)
            => quest != null && quest.RemainingKillCounts.All(count => count <= 0) && Enumerable.Range(0, 3).All(i =>
                quest.NeededItemIds[i] <= 0 || inventory.Where(item => item.ItemId == quest.NeededItemIds[i]).Sum(item => item.Quantity) >= quest.NeededItemCounts[i]);

        public static GameplayMissionCompletion Automatic(WorldMissionDefinition rule, GameplayQuestState quest,
            IReadOnlyList<GameplayItemState> inventory, Vector3 player, IEnumerable<WorldEntity> entities, Func<int, int> sightRange)
        {
            if (rule == null || quest == null || quest.TaskId != rule.TaskId || !ObjectivesReady(quest, inventory)) return null;
            if (rule.IsTechnical && rule.Type == 7) return null;
            var npcs = entities.Where(npc => npc.Kind == WorldEntityKind.Npc && npc.Hp > 0 && !npc.Hidden).ToArray();
            WorldEntity target = null, escort = null;
            if (rule.EndNpc > 0)
            {
                if (rule.Type != 2 && rule.Type != 6) return null;
                int radius = Math.Min(1600, sightRange(rule.EndNpc));
                if (radius <= 0) return null;
                target = npcs.Where(npc => npc.NpcType == rule.EndNpc && Distance(player, npc) < radius / 100f).OrderBy(npc => Distance(player, npc)).FirstOrDefault();
                if (target == null) return null;
            }
            else if (!rule.IsTechnical && !(rule.KillCounts?.Any(count => count > 0) == true || rule.ItemCounts?.Any(count => count > 0) == true)) return null;
            if (rule.EscortNpc > 0)
            {
                escort = npcs.FirstOrDefault(npc => npc.NpcType == rule.EscortNpc);
                if (escort == null || target != null && Vector3.Distance(Position(escort), Position(target)) >= 5) return null;
            }
            return new GameplayMissionCompletion { Task = rule.TaskId, Npc = target?.Id ?? 0, Escort = escort?.Id ?? 0, RequiresRewardConfirmation = rule.RewardId > 0 && !rule.IsTechnical };
        }
        static float Distance(Vector3 point, WorldEntity npc) => Vector3.Distance(point, Position(npc));
        static Vector3 Position(WorldEntity npc) => WorldCoordinates.FromServer(npc.X, npc.Y, npc.Z);
    }
}

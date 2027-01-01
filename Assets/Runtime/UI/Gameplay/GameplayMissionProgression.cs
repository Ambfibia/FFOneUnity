using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using UnityEngine;

namespace FFOne.UI
{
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
            if (!actor || !actor.isActiveAndEnabled || !actor.IsNpc || actor.Entity.Hidden || actor.Entity.Scenery ||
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
    }
}

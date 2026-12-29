#if UNITY_EDITOR || DEBUG
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.World;
using Newtonsoft.Json;
using UnityEngine;

namespace FFOne.UI
{
    public sealed partial class LiveGameplayInstanceSmoke
    {
        sealed class MissionAction
        {
            [JsonProperty("kind")] public string Kind { get; private set; }
            [JsonProperty("task")] public int Task { get; private set; }
            [JsonProperty("npcType")] public int NpcType { get; private set; }
            [JsonProperty("npcX")] public int NpcX { get; private set; }
            [JsonProperty("npcY")] public int NpcY { get; private set; }
            [JsonProperty("npcZ")] public int NpcZ { get; private set; }
            [JsonProperty("escortType")] public int EscortType { get; private set; }
            [JsonProperty("nextTask")] public int NextTask { get; private set; }
            [JsonProperty("item")] public int ItemId { get; private set; }
            [JsonProperty("slot")] public int Slot { get; private set; }
        }

        readonly List<ProtocolFrame> missionFrames = new();
        bool observingMissions;

        async Task BeforeMissionWarp(Case item, Edge edge)
        {
            if (!observingMissions && (edge.BeforeMission?.Length > 0 || edge.AfterMission?.Length > 0))
            { frontend.NetworkEventReceived += ObserveMission; observingMissions = true; }
            await MissionActions(item, edge.BeforeMission);
            missionFrames.Clear();
        }
        Task AfterMissionWarp(Case item, Edge edge) => MissionActions(item, edge.AfterMission);
        void ObserveMission(NetworkEvent value)
        { if (value.IsShard && value.Kind == NetworkEventKind.Packet) missionFrames.Add(value.Frame); }

        async Task<WorldEntity> MissionActor(Case item, MissionAction action)
        {
            frontend.LiveWorld.MovementEnabled = false;
            await frontend.LiveMoveTo(action.NpcX, action.NpcY, action.NpcZ);
            WorldEntity npc = null;
            await Wait(() => (npc = frontend.LiveWorld.Replicas.Session.Entities.FirstOrDefault(e => e.Kind == WorldEntityKind.Npc &&
                e.NpcType == action.NpcType && e.Hp > 0 && Math.Abs(e.X - action.NpcX) < 1000 && Math.Abs(e.Y - action.NpcY) < 1000)) != null,
                $"map {item.Map}: live mission actor {action.NpcType} enters native interest");
            return npc;
        }

        async Task MissionActions(Case item, MissionAction[] actions)
        {
            foreach (var action in actions ?? Array.Empty<MissionAction>())
            {
                bool Reply(uint type) => missionFrames.Any(f => f.PacketType == type && ProtocolGameplay.I(f.Payload, 0) == action.Task);
                switch (action.Kind)
                {
                    case "equip":
                        if (frontend.LiveState.Snapshot.Equipment[0].ItemId == action.ItemId) break;
                        Check(frontend.LiveState.Snapshot.Inventory[action.Slot].ItemId == action.ItemId,
                            $"map {item.Map}: accepted melee weapon {action.ItemId} is loaded from ordinary saved inventory");
                        await frontend.LiveUi.RequestItemMove(ItemContainer.Inventory, action.Slot, ItemContainer.Equipment, 0);
                        await Wait(() => frontend.LiveState.Snapshot.Equipment[0].ItemId == action.ItemId,
                            $"map {item.Map}: native inventory equips weapon {action.ItemId} through the server level gate");
                        break;
                    case "failure":
                        await Wait(() => missionFrames.Concat(frontend.Session.World.BootstrapPackets ?? Array.Empty<ProtocolFrame>())
                            .Any(f => f.PacketType == 0x3100001f && ProtocolGameplay.I(f.Payload, 0) == action.Task &&
                            ProtocolGameplay.I(f.Payload, 4) == 12), $"map {item.Map}: server commits InstanceLeft failure {action.Task} to {action.NextTask}");
                        Check(!frontend.LiveState.Snapshot.CompletedMissions.Contains(842), $"map {item.Map}: route transition does not complete or reward Nano mission 842");
                        break;
                    case "start":
                        if (action.EscortType > 0) await MissionActor(item, action);
                        // The production frontend starts the successor, including its
                        // real escort ID. Acceptance waits for its server acknowledgment.
                        await Wait(() => frontend.LiveState.Snapshot.RunningQuests.Any(q => q.TaskId == action.Task),
                            $"map {item.Map}: native mission lifecycle starts task {action.Task} through normal server gates");
                        break;
                    case "complete":
                        var target = action.NpcType > 0 ? await MissionActor(item, action) : null;
                        var rule = WorldMissionCatalog.Load().Find(action.Task);
                        if (rule.Type == 2 || rule.Type == 6)
                        {
                            await Wait(() => Reply(0x3100001e), $"map {item.Map}: native mission checker completes actual objective {action.Task}");
                            break;
                        }
                        missionFrames.Clear(); await frontend.Session.CompleteTaskAsync(action.Task, target?.Id ?? 0);
                        await Wait(() => Reply(0x3100001e) || Reply(0x3100001f), $"map {item.Map}: real objective {action.Task} receives a server decision");
                        Check(Reply(0x3100001e) && !Reply(0x3100001f), $"map {item.Map}: actual objective completes task {action.Task}");
                        break;
                    case "defeat":
                        var enemy = await MissionActor(item, action);
                        missionFrames.Clear(); float deadline = Time.realtimeSinceStartup + 90;
                        while (!missionFrames.Any(f => f.PacketType == 0x31000034 && ProtocolGameplay.I(f.Payload, 0) == action.NpcType))
                        {
                            if (Time.realtimeSinceStartup >= deadline) throw new TimeoutException("Native mission enemy was not defeated.");
                            if (frontend.LiveState.Snapshot.Hp <= 0) throw new InvalidOperationException("Mission character died during the actual encounter.");
                            if (!frontend.LiveWorld.Replicas.Session.TryGet(WorldEntityKind.Npc, enemy.Id, out var current) || current.Hp <= 0)
                            {
                                float rewardDeadline = Time.realtimeSinceStartup + 5;
                                await Wait(() => missionFrames.Any(f => f.PacketType == 0x31000034 && ProtocolGameplay.I(f.Payload, 0) == action.NpcType),
                                    $"map {item.Map}: original death lifecycle publishes authoritative kill credit",
                                    () => Time.realtimeSinceStartup >= rewardDeadline ? "Kill credit did not follow the actual death within five seconds." : null);
                                break;
                            }
                            await frontend.LiveMoveTo(current.X - 100, current.Y, current.Z);
                            int first = missionFrames.Count;
                            frontend.LiveWorld.PlayAttack(); await frontend.Session.AttackNpcsAsync(new[] { enemy.Id });
                            await Wait(() => missionFrames.Skip(first).Any(f => f.PacketType == ProtocolGameplay.AttackSuccess),
                                $"map {item.Map}: ordinary mission attack is acknowledged");
                            var hits = missionFrames.Skip(first).Where(f => ProtocolGameplay.TryCombat(f, out _)).SelectMany(f => {
                                ProtocolGameplay.TryCombat(f, out var result); return result.Hits; }).Where(h => h.Id == enemy.Id).ToArray();
                            Check(hits.Length > 0, $"map {item.Map}: ordinary weapon attack reports target damage {hits.LastOrDefault().Damage}");
                            float next = Time.realtimeSinceStartup + 1;
                            while (Time.realtimeSinceStartup < next) await Task.Yield();
                        }
                        Check(missionFrames.Where(f => ProtocolGameplay.TryCombat(f, out _)).SelectMany(f => {
                            ProtocolGameplay.TryCombat(f, out var result); return result.Hits; }).Any(h => h.Id == enemy.Id && h.Hp == 0 && h.Damage > 0),
                            $"map {item.Map}: ordinary attacks reduce enemy {action.NpcType} to zero HP before kill credit");
                        Check(frontend.LiveState.Snapshot.RunningQuests.Any(q => q.TaskId == action.Task && q.RemainingKillCounts.All(n => n == 0)) ||
                            missionFrames.Any(f => f.PacketType == 0x3100001e && ProtocolGameplay.I(f.Payload, 0) == action.Task),
                            $"map {item.Map}: native journal applies actual mission kill credit");
                        Check(frontend.LiveWorld.Replicas.Session.Entities.Any(e => e.Kind == WorldEntityKind.Npc && e.NpcType == 3338 && e.Hp > 0),
                            $"map {item.Map}: assigned escort survives the encounter");
                        break;
                    default: throw new InvalidOperationException("Unknown mission acceptance action: " + action.Kind);
                }
            }
        }
    }
}
#endif

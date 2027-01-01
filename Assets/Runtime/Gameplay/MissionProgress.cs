using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Network;
using FFOne.UI;
using FFOne.World;
using UnityEngine;

namespace FFOne.Gameplay
{
    /// <summary>One shard session, including task chains that continue across map transitions.</summary>
    internal sealed class MissionProgress : IDisposable
    {
        readonly GameplayUiSession session;
        readonly FusionClient client;
        readonly NetworkWorldController world;
        readonly Func<bool> transitioning;
        readonly CancellationToken cancellation;
        readonly GameplayCommands commands;
        readonly Dictionary<int, float> retryAt = new();
        readonly Dictionary<int, float> deadlines = new();
        readonly HashSet<int> presentedRewards = new();
        readonly HashSet<int> pendingFollowUps = new();
        float nextCheck;
        bool disposed;

        internal event Action<int, WorldEntity> RewardOffered;
        internal event Action<string> InteractionError;

        internal MissionProgress(GameplayUiSession session, NetworkWorldController world, FusionClient client,
            CancellationToken cancellation, GameplayCommands commands, Func<bool> transitioning)
        {
            this.session = session;
            this.client = client;
            this.world = world;
            this.transitioning = transitioning;
            this.cancellation = cancellation;
            this.commands = commands;
            session.MissionEdge += OnMissionEdge;
            session.MissionRejected += OnMissionRejected;
            session.FollowUpTask += OnFollowUp;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            session.MissionEdge -= OnMissionEdge;
            session.MissionRejected -= OnMissionRejected;
            session.FollowUpTask -= OnFollowUp;
            RewardOffered = null;
            InteractionError = null;
        }

        bool Active => !disposed && !cancellation.IsCancellationRequested;
        bool WorldReady => world && world.LocalReady && client.IsWorldLoaded && !transitioning();

        void OnMissionEdge(int task, GameplayMissionEdge edge)
        {
            retryAt.Remove(task);
            presentedRewards.Remove(task);
            deadlines.Remove(task);
            if (edge != GameplayMissionEdge.Start) return;
            // Only a live TASK_START supplies the remaining time. PC_LOAD does not.
            int seconds = session.Snapshot.RunningQuests.FirstOrDefault(q => q.TaskId == task)?.GrantedTimeSeconds ?? 0;
            if (seconds > 0) deadlines[task] = Time.unscaledTime + seconds;
        }

        void OnMissionRejected(int task, int reason)
        {
            // Leave time to clear inventory after InventoryFull.
            retryAt[task] = Time.unscaledTime + (reason == 13 ? 10 : 2);
        }

        internal int? TimeRemaining(int task) => deadlines.TryGetValue(task, out float end)
            ? Mathf.Max(0, Mathf.CeilToInt(end - Time.unscaledTime)) : null;

        internal bool CanInteractWithMissionMarker(int type) =>
            MissionRules.CanInteractWithMissionMarker(type, WorldMissionCatalog.Load(), session.Snapshot);

        internal int TrackedTalkNpc()
        {
            var quest = session.TrackedQuest();
            return quest == null ? 0 : session.MissionDefinition(quest.TaskId)?.TalkNpc ?? 0;
        }

        internal Task StartNpcMission(int task, int giver)
        {
            var rule = session.MissionDefinition(task) ?? throw new ProtocolException("Unknown mission task: " + task);
            int escort = 0;
            if (rule.EscortNpc > 0)
            {
                escort = NearbyNpc(rule.EscortNpc, 8, nearest: true);
                if (escort == 0) throw new InvalidOperationException("The mission escort is not nearby: " + rule.EscortNpc);
            }
            return client.StartTaskAsync(task, giver, escort, cancellation);
        }

        internal Task EndNpcMission(int task, int npc) => client.CompleteTaskAsync(task, npc, cancellationToken: cancellation);
        internal Task StopMission(int task) => client.StopTaskAsync(task, cancellation);
        internal Task TrackMission(int id) => client.TrackMissionAsync(id, cancellation);

        // A technical trigger may also be a normal mission or service contact.
        internal bool ActivateTechnicalMissions(WorldEntity npc)
        {
            var state = session.Snapshot;
            var rules = WorldMissionCatalog.Load();
            bool handled = false;
            foreach (var quest in state.RunningQuests)
            {
                var rule = rules.Find(quest.TaskId);
                if (!MissionRules.CanEndTechnicalAt(rule, npc.NpcType) ||
                    !MissionRules.ObjectivesReady(quest, state.QuestInventory)) continue;
                _ = SendTechnicalMission(rule, npc.Id, running: true);
                handled = true;
            }
            foreach (var rule in rules.OffersForNpc(npc.NpcType))
            {
                if (!rule.IsTechnical || !MissionRules.MeetsMissionRequirements(rule, rules, state)) continue;
                _ = SendTechnicalMission(rule, npc.Id, running: false);
                handled = true;
            }
            return handled && !MissionRules.HasNpcMissions(npc.NpcType, rules, state);
        }

        async Task SendTechnicalMission(WorldMissionDefinition rule, int npc, bool running)
        {
            try
            {
                if (running)
                    await session.SubmitMissionEndAsync(rule.TaskId, false, () => EndNpcMission(rule.TaskId, npc));
                else if (rule.Type == 7)
                    await EndNpcMission(rule.TaskId, npc);
                else
                    await StartNpcMission(rule.TaskId, npc);
            }
            catch (Exception error)
            {
                if (Active) InteractionError?.Invoke(error.Message);
            }
        }

        int NearbyNpc(int type, float range, bool giver = false, bool nearest = false)
        {
            if (!world || !world.Player || !world.Replicas) return 0;
            int id = 0;
            var position = world.Player.position;
            foreach (var actor in world.Replicas.Actors)
            {
                var npc = actor.Entity;
                if (npc.Kind != WorldEntityKind.Npc || npc.NpcType != type || npc.Hp <= 0 ||
                    npc.Hidden || giver && !npc.Interactable) continue;
                float distance = Vector3.Distance(actor.transform.position, position);
                if (distance <= range && (id == 0 || distance < range))
                {
                    if (!nearest) return npc.Id;
                    range = distance;
                    id = npc.Id;
                }
            }
            return id;
        }

        void OnFollowUp(int task, WorldMissionDefinition completed) =>
            _ = commands.SendBackgroundAsync(() => StartFollowUpMission(task, completed));

        async Task StartFollowUpMission(int task, WorldMissionDefinition completed)
        {
            if (!pendingFollowUps.Add(task)) return;
            try
            {
                var rule = session.MissionDefinition(task) ?? throw new ProtocolException("Unknown outgoing mission task: " + task);
                float escortRange = MissionRules.FollowUpEscortRange(rule, completed);
                float deadline = Time.realtimeSinceStartup + 120;
                while (Active)
                {
                    if (WorldReady && (rule.MapNumber == 0 || rule.MapNumber == world.MapNumber))
                    {
                        int giver = rule.GiverNpc > 0 ? NearbyNpc(rule.GiverNpc, 8, giver: true) : 0;
                        int escort = rule.EscortNpc > 0 ? NearbyNpc(rule.EscortNpc, escortRange) : 0;
                        if ((rule.GiverNpc <= 0 || giver > 0) && (rule.EscortNpc <= 0 || escort > 0))
                        {
                            await client.StartTaskAsync(task, giver, escort, cancellation);
                            return;
                        }
                    }
                    if (Time.realtimeSinceStartup >= deadline)
                        throw new TimeoutException("Outgoing mission task is waiting for its map, giver or escort: " + task);
                    await Task.Yield();
                }
            }
            finally
            {
                pendingFollowUps.Remove(task);
            }
        }

        internal void Advance(bool canOfferReward)
        {
            float now = Time.unscaledTime;
            if (!Active || now < nextCheck || !WorldReady || session.Snapshot.Hp <= 0) return;
            nextCheck = now + .2f;
            var state = session.Snapshot;
            var rules = WorldMissionCatalog.Load();
            var replicas = world.Replicas.Session;
            foreach (var quest in state.RunningQuests)
            {
                if (quest.TaskId <= 0 || retryAt.TryGetValue(quest.TaskId, out float retry) && now < retry) continue;
                var rule = rules.Find(quest.TaskId);
                if (!MissionRules.ArrivedAtMissionMap(rule, rules, world.MapNumber)) continue;
                var intent = MissionRules.Automatic(rule, quest, state.QuestInventory,
                    world.Player.position, replicas.Entities, type => WorldNpcCatalog.Load().Find(type)?.SightRange ?? 0);
                if (intent == null) continue;
                if (!intent.RequiresRewardConfirmation)
                {
                    _ = commands.SendBackgroundAsync(() => session.SubmitMissionEndAsync(intent.Task, true, () =>
                        client.CompleteTaskAsync(intent.Task, intent.Npc, escortId: intent.Escort, cancellationToken: cancellation)));
                    continue;
                }
                if (!canOfferReward || RewardOffered == null || !presentedRewards.Add(intent.Task)) continue;
                canOfferReward = false;
                replicas.TryGet(WorldEntityKind.Npc, intent.Npc, out var npc);
                RewardOffered(intent.Task, npc);
            }
        }
    }
}

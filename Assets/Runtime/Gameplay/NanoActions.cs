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
    internal sealed class NanoActions
    {
        readonly GameplayUiSession session;
        readonly NetworkWorldController world;
        readonly FusionClient client;
        readonly CancellationToken cancellation;
        readonly GameplayCommands commands;
        readonly NanoCooldowns cooldowns = new();

        internal NanoActions(GameplayUiSession session, NetworkWorldController world, FusionClient client,
            CancellationToken cancellation, GameplayCommands commands)
        {
            this.session = session;
            this.world = world;
            this.client = client;
            this.cancellation = cancellation;
            this.commands = commands;
        }

        static GameplayNanoState InSlot(GameplayUiState state, int slot)
        {
            if (slot < 0 || slot >= state.NanoSlots.Count) return default;
            int id = state.NanoSlots[slot];
            if (id > 0)
                for (int i = 0; i < state.Nanos.Count; i++)
                    if (state.Nanos[i].Id == id) return state.Nanos[i];
            return default;
        }

        internal static bool CanSummon(GameplayNanoState nano, int maximumStamina) =>
            nano.IsOwned && nano.SkillId > 0 && maximumStamina > 0 && nano.Stamina * 5 > maximumStamina;

        internal Task ToggleAsync(int slot)
        {
            var state = session.Snapshot;
            if (slot < 0 || slot >= state.NanoSlots.Count) return Task.CompletedTask;
            int requested = state.ActiveNanoSlot == slot ? -1 : slot;
            if (requested >= 0)
            {
                var nano = InSlot(state, slot);
                if (!CanSummon(nano, GameplayUiCatalog.Load().Nano(nano.Id)?.NanoMaxStamina ?? 0))
                    return Task.CompletedTask;
            }
            return commands.SendAsync(() => client.ActivateNanoAsync(requested, cancellation));
        }

        internal Task ChargeAsync() => commands.SendAsync(() => client.ChargeNanoAsync(cancellation));

        internal float Remaining(int slot)
        {
            var nano = InSlot(session.Snapshot, slot);
            return cooldowns.Remaining(nano.Id, nano.SkillId, Time.unscaledTime);
        }

        bool TryGetReadySkill(bool transitioning, out GameplayNanoState nano, out WorldSkillDefinition skill)
        {
            var state = session.Snapshot;
            int slot = state.ActiveNanoSlot;
            nano = InSlot(state, slot);
            skill = null;
            if (!nano.IsOwned || PlayerCombat.IsUnavailable(world, state, transitioning)) return false;
            skill = WorldSkillCatalog.Load().Find(nano.SkillId);
            return skill != null && skill.CanActivate(nano.Stamina, state.HasBuff(21 + slot)) &&
                cooldowns.Remaining(nano.Id, skill.Id, Time.unscaledTime) <= 0;
        }

        internal bool CanTarget(NetworkEntityView target, bool transitioning) =>
            target && TryGetReadySkill(transitioning, out _, out var power) &&
            CanTargetEnemy(power, target, world.Player.position, world.NanoDirection(target));

        internal Task UseSkillAsync(bool transitioning)
        {
            if (!TryGetReadySkill(transitioning, out var nano, out var skill)) return Task.CompletedTask;
            var state = session.Snapshot;
            int[] targets;
            int focus;
            if (skill.IsRecall || skill.TargetType == 3)
            {
                focus = 0;
                targets = Array.Empty<int>();
            }
            else if (skill.TargetType == 1)
            {
                if (!TrySelectNanoTargets(skill, out focus, out targets)) return Task.CompletedTask;
            }
            else
            {
                focus = state.PlayerId;
                targets = FriendlyNanoTargets(skill, focus, world.Player.position, world.Replicas.Actors);
            }
            return commands.SendAsync(() => SendSkillAsync(state.ActiveNanoSlot, nano, skill, targets, focus));
        }

        internal async Task SendSkillAsync(int slot, GameplayNanoState nano, WorldSkillDefinition skill,
            IReadOnlyList<int> targets, int focus)
        {
            float requested = Time.unscaledTime;
            await client.UseNanoSkillAsync(targets, focus, cancellation);
            if (cancellation.IsCancellationRequested || !world || !session.Snapshot.IsActive) return;
            cooldowns.Start(nano.Id, skill.Id, skill.Cooldown, requested);
            // Recall and movement can complete without a NANO_SKILL_USE_SUCC packet.
            var companion = world.LocalNano;
            if (companion) companion.ShowSkill(nano.Id, skill.Id);
            if (skill.MovementPower != null) world.LaunchNanoMovement(skill, slot);
        }

        internal static int[] FriendlyNanoTargets(WorldSkillDefinition skill, int casterId,
            Vector3 origin, IEnumerable<NetworkEntityView> actors)
        {
            const int HealHp = 2, FriendlyPlayers = 2, SelfArea = 5;
            if (skill.Type != HealHp || skill.TargetType != FriendlyPlayers || skill.TargetingType != SelfArea)
                return new[] { casterId };
            // Group skills are resolved by the shard. Local heals require explicit player IDs, including the caster.
            float radiusSquared = skill.Area * skill.Area;
            return actors.Where(actor => actor && actor.Entity is { Kind: WorldEntityKind.Player, Hidden: false, Hp: > 0, Id: > 0 })
                .Where(actor => (actor.transform.position - origin).sqrMagnitude <= radiusSquared)
                .OrderBy(actor => (actor.transform.position - origin).sqrMagnitude)
                .ThenBy(actor => actor.Entity.Id)
                .Select(actor => actor.Entity.Id).Prepend(casterId).Distinct()
                .Take(Mathf.Clamp(skill.TargetCount, 1, ProtocolNanoSkill.MaxTargets)).ToArray();
        }

        bool TrySelectNanoTargets(WorldSkillDefinition skill, out int focus, out int[] targets)
        {
            const int Cone = 3, SelfArea = 5, TargetArea = 6;
            bool centeredOnCaster = skill.TargetingType == SelfArea;
            var origin = world.Player.position;
            NetworkEntityView primary = null;
            if (!centeredOnCaster)
            {
                var aim = world.Target();
                if (CanTargetEnemy(skill, aim, origin, world.NanoDirection(aim))) primary = aim;
            }
            focus = 0;
            targets = Array.Empty<int>();
            if (!centeredOnCaster && !primary) return false;
            if (primary) focus = primary.Entity.Id;
            if (skill.TargetingType != Cone && skill.TargetingType != SelfArea && skill.TargetingType != TargetArea)
            {
                if (primary) targets = new[] { focus };
                return targets.Length != 0;
            }

            var center = skill.TargetingType == TargetArea ? primary.transform.position : origin;
            var facing = world.NanoDirection(primary);
            var enemies = world.Replicas.Actors
                .Where(actor => PlayerCombat.ValidEnemy(actor) && actor != primary)
                .Select(actor => (actor, distance: NanoTargetDistanceSquared(skill, actor, center, facing)))
                .Where(hit => hit.distance < float.PositiveInfinity)
                .OrderBy(hit => hit.distance)
                .Select(hit => hit.actor);
            if (primary) enemies = enemies.Prepend(primary);
            targets = enemies.Take(Mathf.Min(ProtocolNanoSkill.MaxTargets, skill.TargetCount)).Select(actor => actor.Entity.Id).ToArray();
            return targets.Length != 0;
        }

        internal static bool CanTargetEnemy(WorldSkillDefinition skill, NetworkEntityView actor, Vector3 origin, Vector3 facing = default) =>
            skill is { Passive: false, TargetType: 1, TargetingType: 1 or 3 or 5 or 6 } &&
            PlayerCombat.ValidEnemy(actor) && (skill.TargetingType is 3 or 5
                ? NanoTargetDistanceSquared(skill, actor, origin, facing) < float.PositiveInfinity
                : Vector3.Distance(origin, actor.transform.position) < skill.Range + TargetExtent(actor));

        static float TargetExtent(NetworkEntityView actor) =>
            Mathf.Max(actor.Definition?.Radius ?? 0, (actor.Definition?.Height ?? 0) * .5f);
        // NpcContainer sorts by the same 3D distance used to test the target bounds.
        static float NanoTargetDistanceSquared(WorldSkillDefinition skill, NetworkEntityView actor,
            Vector3 center, Vector3 facing)
        {
            float height = actor.Definition?.Height ?? 0;
            Vector3 delta = actor.transform.position - center;
            bool cone = skill.TargetingType == 3;
            if (cone)
            {
                delta = WeaponTargetCone.NearestOffset(center, actor.transform.position, height);
                if (facing != Vector3.zero && Vector3.Angle(facing, delta) * Mathf.Deg2Rad > skill.Angle * (3.14f / 180f))
                    return float.PositiveInfinity;
            }
            else delta.y += height * .5f;
            float range = (cone ? skill.Range : skill.Area) + TargetExtent(actor);
            return delta.sqrMagnitude < range * range ? delta.sqrMagnitude : float.PositiveInfinity;
        }
    }
}

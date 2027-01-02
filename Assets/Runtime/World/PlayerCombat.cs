using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Gameplay;
using FFOne.Network;
using FFOne.UI;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace FFOne.World
{
    // One instance per world entry. Weapon timing and queued shots belong to the
    // player even when the HUD is hidden or its windows are rebuilt.
    internal sealed class PlayerCombat : IDisposable
    {
        const int HandSlot = 0, ReserveWeaponSlot = 7;
        readonly NetworkWorldController world;
        readonly GameplayUiSession state;
        readonly FusionClient client;
        readonly GameplayCommands commands;
        readonly CancellationToken lifetime;
        readonly WeaponAttackCooldown weaponCooldown = new();
        readonly ProjectileAttackInput projectileInput = new();
        readonly Vector3[] grenadeAimPoints = new Vector3[GrenadeAimArc.PointCount];
        readonly WorldCastBuffer projectileAimHits = new();
        Vector3 grenadeViewDirection;
        float nextWeaponChange;

        internal bool CanAttackPlayers { get; }
        internal double WeaponReadyAt => weaponCooldown.ReadyAt;
        internal WorldWeaponDefinition ProjectileWeapon { get; private set; }
        internal Vector3? QueuedProjectileDirection { get; private set; }

        internal PlayerCombat(NetworkWorldController world, GameplayUiSession state, int userLevel,
            FusionClient client, GameplayCommands commands, CancellationToken lifetime)
        {
            this.world = world;
            this.state = state;
            this.client = client;
            this.commands = commands;
            this.lifetime = lifetime;
            CanAttackPlayers = userLevel is >= 0 and <= 30;
            world.Combat = state.Combat;
            world.ProjectileImpacted += ReportProjectileImpact;
        }

        public void Dispose()
        {
            world.ProjectileImpacted -= ReportProjectileImpact;
            if (world && world.Combat == state.Combat) world.Combat = null;
            weaponCooldown.Reset();
            CancelProjectileInput();
        }

        internal void Advance(float now)
        {
            var combat = state.Combat;
            combat.Advance(now, state.Snapshot.Hp <= 0);
            if (!state.Snapshot.IsTutorial && client.IsWorldLoaded && !lifetime.IsCancellationRequested &&
                combat.TryBeginSend(now, out bool active))
                _ = commands.SendBackgroundAsync(() => SendCombatModeAsync(combat, active));
        }

        async Task SendCombatModeAsync(WorldCombatState combat, bool active)
        {
            bool sent = false;
            try
            {
                await client.SetCombatAsync(active, lifetime);
                sent = true;
            }
            finally
            {
                combat.FinishSend(active, sent, Time.realtimeSinceStartup);
            }
        }

        void ReportProjectileImpact(ProjectileImpact impact)
        {
            if (lifetime.IsCancellationRequested || !client.IsWorldLoaded) return;
            var position = WorldCoordinates.ToServer(impact.Position);
            _ = commands.SendAsync(() => client.HitProjectileAsync(impact.Mode, impact.Slot,
                position.x, position.y, position.z, impact.Targets, lifetime));
        }

        internal static bool IsUnavailable(NetworkWorldController world, GameplayUiState state, bool transitioning) =>
            !world || !world.AimReady || transitioning || world.Riding || world.Ziplining || world.Sliding ||
            state.Hp <= 0 || state.VehicleMounted || state.HasBuff(10) || state.HasBuff(11) || state.HasBuff(12);

        internal static bool ValidEnemy(NetworkEntityView actor) =>
            actor && actor.Hostile && actor.Entity is { Hidden: false, Hp: > 0 };

        internal Task ChangeEquippedWeaponAsync(float now)
        {
            if (now < nextWeaponChange || state.Inventory.WeaponChangePending || lifetime.IsCancellationRequested)
                return Task.CompletedTask;
            // GameCondition.IsCallCoolTime(2) consumes one second even if neither slot can move.
            nextWeaponChange = now + 1f;
            return WeaponMove(state.Snapshot.Equipment) is { } move
                ? state.Inventory.MoveAsync(ItemContainer.Equipment, move.From, ItemContainer.Equipment, move.To)
                : Task.CompletedTask;
        }

        internal static (int From, int To)? WeaponMove(IReadOnlyList<GameplayItemState> equipment)
        {
            if (equipment.Count <= ReserveWeaponSlot) return null;
            var hand = equipment[HandSlot];
            var reserve = equipment[ReserveWeaponSlot];
            if (!reserve.IsEmpty && reserve.ItemType == 0 && WorldWeaponCatalog.Load().Find(reserve.ItemId) != null)
                return (ReserveWeaponSlot, HandSlot);
            if (reserve.IsEmpty && !hand.IsEmpty && hand.ItemType == 0)
                return (HandSlot, ReserveWeaponSlot);
            return null;
        }

        internal bool WeaponAttackReady(bool transitioning) =>
            !lifetime.IsCancellationRequested && client.IsWorldLoaded && !IsUnavailable(world, state.Snapshot, transitioning) &&
            weaponCooldown.IsReady(Time.realtimeSinceStartupAsDouble);

        void StartWeaponAttack(WorldWeaponDefinition weapon, Func<Task> send)
        {
            _ = commands.SendAsync(() =>
            {
                var write = send();
                return weaponCooldown.StartWrite(write, Time.realtimeSinceStartupAsDouble, weapon?.Delay ?? 1);
            });
            world.PlayAttack(weapon?.EquipType ?? 0);
        }

        internal bool TryFireWeapon(NetworkEntityView focus, WeaponSelection selection, bool transitioning,
            bool directProjectile = false, Vector3? contact = null)
        {
            var snapshot = state.Snapshot;
            int item = snapshot.Equipment[HandSlot].ItemId;
            var weapon = WorldWeaponCatalog.Load().Find(item);
            bool projectile = weapon?.Projectile == true;
            bool character = focus && focus.Entity.Kind == WorldEntityKind.Player && CanAttackPlayers;
            if (item > 0 && weapon == null) return false;
            if (!projectile && focus && !focus.Hostile && !character) return false;
            if (!WeaponAttackReady(transitioning)) return true;
            if (projectile)
            {
                if (directProjectile)
                    FireProjectile(weapon, ProjectileDirection(weapon, world.Player.position + Vector3.up * .8f, focus));
                return true;
            }
            if (focus && !world.InWeaponReach(focus, weapon))
            {
                focus = null;
                contact = null;
            }
            int[] targets = null;
            if (!focus)
                StartWeaponAttack(weapon, () => client.AttackNpcsAsync(Array.Empty<int>(), lifetime));
            else if (character)
                StartWeaponAttack(weapon, () => client.AttackCharactersAsync(new[] { (WorldEntityKind.Player, focus.Entity.Id) }, lifetime));
            else
            {
                targets = selection.Primary == focus ? selection.Ids() : new[] { focus.Entity.Id };
                StartWeaponAttack(weapon, () => client.AttackNpcsAsync(targets, lifetime));
            }
            world.FocusAttack(focus);
            world.PresentWeaponAttack(weapon, snapshot.WeaponBattery, focus, contact, targets);
            return true;
        }

        internal void CancelProjectileInput()
        {
            if (ProjectileWeapon?.Mode == 6 && world) world.SetGrenadeAim(grenadeAimPoints, 0);
            grenadeViewDirection = default;
            projectileInput.Cancel();
            ProjectileWeapon = null;
            QueuedProjectileDirection = null;
        }

        internal bool ProcessProjectileInput(NetworkEntityView direct, bool pressed, bool held, bool released,
            bool transitioning, out float? rocketDepth)
        {
            rocketDepth = null;
            var weapon = WorldWeaponCatalog.Load().Find(state.Snapshot.Equipment[HandSlot].ItemId);
            if (weapon?.Projectile != true)
            {
                CancelProjectileInput();
                return false;
            }
            if (lifetime.IsCancellationRequested || IsUnavailable(world, state.Snapshot, transitioning) || !world.View || !world.Player)
            {
                CancelProjectileInput();
                return true;
            }
            if (ProjectileWeapon != weapon)
            {
                CancelProjectileInput();
                ProjectileWeapon = weapon;
            }

            var phase = projectileInput.Tick(pressed, held, released, Time.unscaledTimeAsDouble);
            var start = world.Player.position + Vector3.up * .8f;
            bool aiming = phase == ProjectileAttackPhase.Aiming;
            if (weapon.Mode == 6)
            {
                int count = aiming ? PreviewGrenade(start, ProjectileDirection(weapon, start, direct), weapon) : 0;
                if (!aiming) grenadeViewDirection = default;
                world.SetGrenadeAim(grenadeAimPoints, count);
            }
            else if (aiming && !world.SecretCamera)
                rocketDepth = RocketTargetDistance(direct);

            if (phase == ProjectileAttackPhase.Fire)
                QueuedProjectileDirection = ProjectileDirection(weapon, start, direct);
            if (QueuedProjectileDirection is Vector3 directionToFire && !commands.Sending && WeaponAttackReady(transitioning))
            {
                QueuedProjectileDirection = null;
                FireProjectile(weapon, directionToFire);
            }
            return true;
        }

        Vector3 ProjectileDirection(WorldWeaponDefinition weapon, Vector3 start, NetworkEntityView direct)
        {
            if (world.SecretCamera)
            {
                if (!ValidEnemy(direct) || weapon.Range <= 0) return world.Player.forward;
                var target = direct.transform.position + Vector3.up * (.5f * direct.TargetHeight);
                return NetworkProjectileMotor.AssistedDirection(target - start, weapon);
            }
            var view = world.View;
            var ray = view.ViewportPointToRay(new Vector3(.5f, .5f));
            float distance = weapon.Range + Vector3.Distance(view.transform.position, start);
            var point = ray.GetPoint(distance);
            if (NetworkProjectileMotor.Trace(ray.origin, point, projectileAimHits, out var hit)) point = hit.point;
            return Vector3.ClampMagnitude((point - start) / weapon.Range, 1);
        }

        float RocketTargetDistance(NetworkEntityView direct)
        {
            // Reuse the camera's first hit so a target behind a wall cannot close the brackets.
            if (!ValidEnemy(direct)) return float.PositiveInfinity;
            var ray = world.View.ViewportPointToRay(new Vector3(.5f, .5f));
            var center = direct.transform.position + Vector3.up * ((direct.Definition?.Height ?? 0) * .5f);
            float depth = Vector3.Dot(center - ray.origin, ray.direction);
            return depth > 0 ? depth : float.PositiveInfinity;
        }

        int PreviewGrenade(Vector3 start, Vector3 direction, WorldWeaponDefinition weapon)
        {
            // Follow turns and the player's translation immediately. Stabilize
            // only the preview, keeping the firing packet and sweep independent.
            var motion = world.Velocity;
            if (!world.SecretCamera && motion.x * motion.x + motion.z * motion.z > .001f)
            {
                var camera = world.View.transform;
                grenadeViewDirection = GrenadeAimArc.SteadyDirection(grenadeViewDirection,
                    camera.InverseTransformDirection(direction.normalized), Time.deltaTime);
                direction = camera.TransformDirection(grenadeViewDirection);
            }
            else grenadeViewDirection = default;
            grenadeAimPoints[0] = start;
            var target = start + direction * weapon.Range;
            var velocity = NetworkProjectileMotor.InitialVelocity(start, target, weapon.Mode, weapon);
            for (int i = 1; i < grenadeAimPoints.Length; i++)
            {
                float elapsed = weapon.Duration * i / (grenadeAimPoints.Length - 1);
                var next = NetworkProjectileMotor.GrenadePosition(start, velocity, elapsed);
                if (NetworkProjectileMotor.Trace(grenadeAimPoints[i - 1], next, projectileAimHits, out var hit,
                    NetworkProjectileMotor.GrenadeCollisionRadius))
                {
                    grenadeAimPoints[i] = hit.point;
                    return i + 1;
                }
                grenadeAimPoints[i] = next;
            }
            return grenadeAimPoints.Length;
        }

        void FireProjectile(WorldWeaponDefinition weapon, Vector3 direction)
        {
            var start = world.Player.position + Vector3.up * .8f;
            var from = WorldCoordinates.ToServer(start);
            var to = WorldCoordinates.ToServer(start + direction * weapon.Range);
            StartWeaponAttack(weapon, () => client.FireProjectileAsync(weapon.Mode, from.x, from.y, from.z, to.x, to.y, to.z, lifetime));
        }
    }

    internal sealed class WeaponAttackCooldown
    {
        Task pending;
        internal double ReadyAt { get; private set; }
        internal bool IsReady(double now) => pending == null && now >= ReadyAt;

        internal void Reset()
        {
            pending = null;
            ReadyAt = 0;
        }

        internal void Start(double now, double delay) => ReadyAt = now + delay;

        internal Task StartWrite(Task write, double now, double delay)
        {
            Start(now, delay);
            if (write.IsCompleted) return write;
            pending = write;
            return FinishWrite(write);
        }

        async Task FinishWrite(Task write)
        {
            try
            {
                double elapsed = await WriteDuration(write);
                if (pending == write) ReadyAt += elapsed;
            }
            finally
            {
                if (pending == write) pending = null;
            }
        }

        // Count only time spent waiting for the socket, excluding the next Unity frame and the server reply.
        static async Task<double> WriteDuration(Task write)
        {
            long start = Stopwatch.GetTimestamp();
            await write.ConfigureAwait(false);
            return (Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency;
        }
    }

    internal enum ProjectileAttackPhase { Idle, Aiming, Fire }

    internal sealed class ProjectileAttackInput
    {
        const double AimDelay = .15;
        double? aimAt;

        internal ProjectileAttackPhase Tick(bool pressed, bool held, bool released, double now)
        {
            // Only the preview waits for a hold. Even a press and release in
            // the same frame can launch immediately.
            if (pressed) aimAt = now + AimDelay;
            if (!aimAt.HasValue) return ProjectileAttackPhase.Idle;
            if (held) return now >= aimAt.Value ? ProjectileAttackPhase.Aiming : ProjectileAttackPhase.Idle;
            Cancel();
            return released ? ProjectileAttackPhase.Fire : ProjectileAttackPhase.Idle;
        }

        internal void Cancel() => aimAt = null;
    }
}

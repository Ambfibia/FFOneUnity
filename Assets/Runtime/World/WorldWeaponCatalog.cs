using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace FFOne.World
{
    // The 0104 direct attack carries at most three NPCs. Keep one frame's
    // ordered selection for the HUD, the request and all local hit effects.
    internal struct WeaponSelection
    {
        (NetworkEntityView actor, float distance) second, third;
        internal NetworkEntityView Primary { get; }
        internal NetworkEntityView Secondary => second.actor;
        internal NetworkEntityView Tertiary => third.actor;

        internal WeaponSelection(NetworkEntityView primary)
        {
            this = default;
            Primary = primary;
        }

        internal void ConsiderExtra(NetworkEntityView actor, float distance, int limit)
        {
            var candidate = (actor, distance);
            if (Before(candidate, second)) (second, candidate) = (candidate, second);
            if (limit >= 3 && candidate.actor && Before(candidate, third)) third = candidate;
        }

        static bool Before((NetworkEntityView actor, float distance) a, (NetworkEntityView actor, float distance) b) =>
            !b.actor || a.distance < b.distance || a.distance == b.distance && a.actor.Entity.Id < b.actor.Entity.Id;

        internal int[] Ids() => Tertiary ? new[] { Primary.Entity.Id, Secondary.Entity.Id, Tertiary.Entity.Id } :
            Secondary ? new[] { Primary.Entity.Id, Secondary.Entity.Id } :
            Primary ? new[] { Primary.Entity.Id } : Array.Empty<int>();
    }

    // NpcContainer.GetConeList uses camera yaw, but measures from the avatar,
    // not from the third-person camera. XDT m_iAtkAngle is already a half-angle.
    internal readonly struct WeaponTargetCone
    {
        readonly Vector3 player, origin, forward;
        readonly float range, cosine;

        internal WeaponTargetCone(Vector3 player, Vector3 aim, WorldWeaponDefinition weapon,
            float limit = float.PositiveInfinity, bool assisted = false)
        {
            this.player = player;
            origin = player + Vector3.up * .8f;
            forward = (assisted ? aim : Vector3.ProjectOnPlane(aim, Vector3.up)).normalized;
            // AvatarElement defaults for an empty hand.
            range = Mathf.Min(weapon?.Range ?? 2f, limit);
            cosine = Mathf.Cos((weapon?.Angle ?? 90f) * Mathf.Deg2Rad);
            if (assisted) cosine = Mathf.Min(.999999f, cosine);
        }

        internal bool InRange(Vector3 feet, float height, float radius)
        {
            // The shard checks root-to-root distance even on sloping ground.
            float reach = range + Mathf.Max(radius, height * .5f);
            return (feet - player).sqrMagnitude <= reach * reach;
        }

        internal bool TryDistance(Vector3 feet, float height, float radius, out float distance)
        {
            distance = 0;
            if (!InRange(feet, height, radius)) return false;
            return ClearSight(feet, height, radius, cosine, out distance);
        }

        internal bool CanSee(Vector3 feet, float height, float radius) =>
            ClearSight(feet, height, radius, 0, out _);

        internal static Vector3 NearestOffset(Vector3 player, Vector3 feet, float height)
        {
            // Test the nearest point on the vertical axis, so a tall mob
            // doesn't require the player to pitch up to its centre.
            var offset = feet - player;
            offset.y -= .8f;
            offset.y = Mathf.Clamp(0, offset.y, offset.y + height);
            return offset;
        }

        bool ClearSight(Vector3 feet, float height, float radius, float minCosine, out float distance)
        {
            var offset = NearestOffset(player, feet, height);
            distance = offset.magnitude;
            if (distance <= radius) return true;
            if (Vector3.Dot(forward, offset) < minCosine * distance) return false;
            return !Physics.Raycast(origin, offset, distance - radius, ~(1 << 31), QueryTriggerInteraction.Ignore);
        }
    }

    public sealed class WorldWeaponDefinition
    {
        public int Id, Mode, EquipType, Targets, Effect, BoostedEffect;
        public float Range, Radius, Angle, Delay, Duration, GrenadeVerticalSpeed;
        public string[] AttackSounds = Array.Empty<string>(), ChargedAttackSounds = Array.Empty<string>();
        internal WorldBulletDefinition Bullet(bool charged)
        {
            int route = charged && BoostedEffect > 0 ? BoostedEffect : Effect;
            return WorldWeaponCatalog.Load().Bullet(route);
        }

        public bool Projectile => Mode == 5 || Mode == 6;
        public IReadOnlyList<string> Sounds(bool charged) => charged && ChargedAttackSounds.Length != 0 ? ChargedAttackSounds : AttackSounds;
    }
    public sealed class WorldBulletDefinition
    {
        public int Id, Fire, Particle, Impact;
        public float FireScale, Scale, ImpactScale, HideTime, Lifetime;
        public string FireLink, ImpactSound, ImpactLink;
        // For melee the hidden interval and the invisible projectile's lifetime overlap.
        internal float NpcWindUp => Particle > 0 ? HideTime : Mathf.Max(HideTime, Lifetime);
    }
    public sealed class WorldWeaponCatalog
    {
        readonly Dictionary<int, WorldWeaponDefinition> weapons = new();
        readonly Dictionary<int, WorldBulletDefinition> bullets = new();
        const string WeaponTable = "data/tables/xdt";
        const string ProjectileTable = "map/shared/projectiles/catalog";
        static WorldWeaponCatalog cached;
        public IEnumerable<WorldWeaponDefinition> Weapons => weapons.Values;
        public IEnumerable<WorldBulletDefinition> Bullets => bullets.Values;
        public WorldWeaponDefinition Find(int id) => weapons.TryGetValue(id, out var weapon) ? weapon : null;
        public WorldBulletDefinition Bullet(int id) => bullets.TryGetValue(id, out var bullet) ? bullet : null;
        public static WorldWeaponCatalog Load() => cached ??= ContentAssets.Read<NativeDataDocument, WorldWeaponCatalog>(NativeData.Resource(WeaponTable), Read);

        internal static async Task<WorldWeaponCatalog> LoadAsync(CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (cached != null) return cached;
            var weapons = ContentAssets.GetAsync<NativeDataDocument>(NativeData.Resource(WeaponTable), cancellation);
            var projectiles = NativeData.ObjectAsync(ProjectileTable, cancellation);
            await Task.WhenAll(weapons, projectiles);
            cancellation.ThrowIfCancellationRequested();
            // ObjectAsync releases the Addressable after parsing. Build from its result
            // before synchronous combat consumers need the catalog.
            return cached ??= Read(await weapons, await projectiles);
        }

        public static WorldWeaponCatalog Read(NativeDataDocument document) => Read(document, NativeData.Object(ProjectileTable));

        static WorldWeaponCatalog Read(NativeDataDocument document, JObject projectiles)
        {
            var result = new WorldWeaponCatalog();
            int Child(int parent, string key) => parent < 0 ? -1 : document.Children(parent).Where(i => document.Nodes[i].Key == key).DefaultIfEmpty(-1).First();
            int weaponTable = Child(0, "m_pWeaponItemTable");
            int table = Child(weaponTable, "m_pItemData");
            var soundRows = document.Children(Child(weaponTable, "m_pItemSoundData"))
                .Select(row => document.Children(row)
                    .Select(index => document.Nodes[index].Value)
                    .Where(cue => !string.IsNullOrWhiteSpace(cue) && !cue.Equals("null", StringComparison.OrdinalIgnoreCase)
                        && !cue.Equals("ThrownUesr-05.wav", StringComparison.OrdinalIgnoreCase))
                    .Select(cue => System.IO.Path.GetFileNameWithoutExtension(cue.Replace('\\', '/')))
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray()).ToArray();
            string[] Sounds(int index) => index >= 0 && index < soundRows.Length ? soundRows[index] : Array.Empty<string>();
            int Number(int row, string key) { int child = Child(row, key); return child < 0 ? 0 : int.Parse(document.Nodes[child].Value, CultureInfo.InvariantCulture); }
            foreach (int row in document.Children(table))
            {
                int id = Number(row, "m_iItemNumber"); if (id <= 0) continue;
                result.weapons[id] = new WorldWeaponDefinition { Id = id, Mode = Number(row, "m_iTargetMode"), EquipType = Number(row, "m_iEquipType"),
                    Targets = Math.Max(1, Number(row, "m_iTargetNumber")),
                    Effect = Number(row, "m_iEffect1"), BoostedEffect = Number(row, "m_iEffect2"), Range = Number(row, "m_iAtkRange") * .01f,
                    Radius = Number(row, "m_iEffectArea") * .01f, Angle = Number(row, "m_iAtkAngle"), Delay = Math.Max(.1f, Number(row, "m_iDelayTime") * .1f),
                    Duration = Number(row, "m_iDurationTime") * .1f, GrenadeVerticalSpeed = Number(row, "m_iDeliverTime") * .5f,
                    AttackSounds = Sounds(Number(row, "m_iSound1")), ChargedAttackSounds = Sounds(Number(row, "m_iSound2")) };
            }
            foreach (var row in projectiles["rows"])
            {
                var p = row["parameters"]; int id = (int)row["bulletType"];
                result.bullets[id] = new WorldBulletDefinition { Id = id, Fire = (int)p["fireScript"], FireScale = (float)p["fireModelScale"],
                    FireLink = (string)p["fireLink"], Particle = (int)p["particleScript"], Impact = (int)p["successScript"],
                    Scale = (float)p["bulletModelScale"], ImpactScale = (float)p["successModelScale"], Lifetime = (float)p["maximumTimeSeconds"],
                    HideTime = (float)p["hideTimeSeconds"], ImpactSound = (string)p["successSound"], ImpactLink = (string)p["successLink"] };
            }
            // BulletTable 108 (Jack-o'-Lantern) has no published ES665/666 yet.
            // Retain its own timing, sockets and scale with the ordinary mob visuals.
            if (result.Bullet(66) is { } ranged && !result.bullets.ContainsKey(108))
                result.bullets.Add(108, new WorldBulletDefinition
                {
                    Id = 108, Fire = -1, FireLink = "center", HideTime = .2f,
                    Particle = ranged.Particle, Scale = 1.5f, Lifetime = .3f,
                    Impact = ranged.Impact, ImpactLink = "Bip01 Spine1", ImpactScale = 1.5f
                });
            return result;
        }
        // cnAvatarStatus.SetFaceHand reads m_iEquipType, independently of
        // the target mode used for attack and projectile requests.
        public static string AnimationPrefix(int equipType) => equipType switch {
            1 or 2 => "stick", 3 => "pistol", 4 => "rifle", 10 => "bomb", 11 => "rocket", _ => "" };
        public static string AttackClip(int equipType) => AnimationPrefix(equipType) + "attack1upper";

        internal static int AnimationEquipType(FFOne.Network.CharacterInfo character)
        {
            int item = character?.Equipment is { Length: > 0 } ? character.Equipment[0].ItemId : 0;
            return item > 0 ? Load().Find(item)?.EquipType ?? 0 : 0;
        }
    }
}

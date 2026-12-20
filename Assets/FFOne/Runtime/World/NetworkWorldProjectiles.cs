using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.Tutorial;
using UnityEngine;

namespace FFOne.World
{
    // Reward packets identify a type, not a particular instance. Pair each
    // grant once with a nearby death in the same packet burst, in either order.
    internal sealed class FusionMatterDrops
    {
        readonly List<(int Type, Vector3? Position, float Time)> pending = new();

        internal void Clear() => pending.Clear();

        internal bool Match(int npcType, Vector3? position, float now, out Vector3 source)
        {
            source = default;
            while (pending.Count > 0 && now - pending[0].Time > 1) pending.RemoveAt(0);
            for (int i = 0; i < pending.Count; ++i)
            {
                var other = pending[i];
                if (other.Type != npcType || position.HasValue == other.Position.HasValue) continue;
                source = position ?? other.Position.Value;
                pending.RemoveAt(i);
                return true;
            }
            pending.Add((npcType, position, now));
            return false;
        }
    }

    public readonly struct ProjectileImpact
    {
        public readonly int Mode, Slot;
        public readonly Vector3 Position;
        public readonly int[] Targets;
        public ProjectileImpact(int mode, int slot, Vector3 position, int[] targets) { Mode = mode; Slot = slot; Position = position; Targets = targets; }
    }
    public sealed partial class NetworkWorldController
    {
        readonly Dictionary<(int player, int slot), NetworkProjectileMotor> projectiles = new();
        public event Action<ProjectileImpact> ProjectileImpacted;
        public int ProjectileCount => projectiles.Count;
        int projectilePlayerId;
        internal void PresentWeaponAttack(WorldWeaponDefinition weapon, int battery, NetworkEntityView target, Vector3? contact)
        {
            if (weapon == null) return;
            try
            {
                bool charged = battery > 0;
                var bullet = weapon.Bullet(charged);
                var muzzle = avatar?.FindWeaponLink(bullet?.FireLink);
                var start = Player.position + Vector3.up * .8f;
                bool hit = target || contact.HasValue && Vector3.Distance(start, contact.Value) <= weapon.Range;
                Vector3 end = target ? contact ?? target.transform.position + Vector3.up * (target.Definition?.Height * .5f ?? .8f)
                    : hit ? contact.Value : View.transform.position + View.transform.forward *
                        (Vector3.Distance(View.transform.position, start) + weapon.Range);
                NativeCombatEffect.PresentLocalAttack(ownedRoot.transform, weapon, charged, bullet,
                    muzzle ? muzzle.position : start, target ? target.transform : null, end, View,
                    FFOne.UI.FrontendController.AudioGain(Preferences, "effects"), hit);
            }
            catch (Exception error) { Replicas?.ContentFailure("Weapon presentation " + weapon.Id + ": " + error.Message); }
        }

        internal void PresentFusionMatter(Vector3 source)
        {
            if (!Player || !ownedRoot || Vector3.Distance(source, Player.position) > 50) return;
            try
            {
                foreach (int id in TutorialOniProjectile.EffectIds)
                {
                    var drop = NativeCombatEffect.Spawn(ownedRoot.transform, id, 1, true, View, 6, source);
                    drop.AddComponent<TutorialOniProjectile>().Initialize(() => Player.position, false);
                }
            }
            catch (Exception error) { ReportCombatContentFailure("Fusion Matter: " + error.Message); }
        }

        internal void ClearProjectiles()
        {
            foreach (var projectile in projectiles.Values) if (projectile) Destroy(projectile.gameObject);
            projectiles.Clear();
        }
        internal void ReceiveProjectile(ProjectileUpdate update)
        {
            if (update.Phase == ProjectilePhase.Ready) return;
            int owner = update.Own ? projectilePlayerId : update.PlayerId;
            var key = (owner, update.Slot);
            if (update.Phase == ProjectilePhase.Hit)
            {
                if (projectiles.Remove(key, out var old) && old) old.AcknowledgeImpact();
                return;
            }
            if (projectiles.ContainsKey(key)) return; // own ACK and interest broadcast describe one projectile
            var actor = owner == projectilePlayerId ? Player : Replicas.Actors.FirstOrDefault(a => a.Entity.Kind == WorldEntityKind.Player && a.Entity.Id == owner)?.transform;
            if (!actor) return;
            var weapon = WorldWeaponCatalog.Load().Find(update.WeaponId);
            if (weapon == null || !weapon.Projectile) { ReportCombatContentFailure("Unknown accepted projectile weapon " + update.WeaponId); return; }
            if (owner != projectilePlayerId) actor.GetComponent<NetworkEntityView>()?.Animate("attack1");
            var bullet = WorldWeaponCatalog.Load().Bullet(update.Charged ? weapon.BoostedEffect : weapon.Effect);
            if (bullet == null) { ReportCombatContentFailure("Missing accepted bullet route for weapon " + weapon.Id); return; }
            var source = update.HasStart ? WorldCoordinates.FromServer(update.X, update.Y, update.Z) : actor.position + Vector3.up * .8f;
            var target = WorldCoordinates.FromServer(update.ToX, update.ToY, update.ToZ);
            var root = new GameObject("Native projectile " + owner + ":" + update.Slot); root.transform.SetParent(ownedRoot.transform, false);
            var motor = root.AddComponent<NetworkProjectileMotor>(); projectiles[key] = motor;
            float volume = FFOne.UI.FrontendController.AudioGain(Preferences, "effects");
            try
            {
                motor.Initialize(source, target, update.Mode, weapon, bullet, View, point =>
                {
                    if (!this || !ownedRoot) return;
                    if (owner == projectilePlayerId)
                    {
                        var targets = Replicas.Actors.Where(a => a.Entity.Kind == WorldEntityKind.Npc && a.Hostile && a.Entity.Hp > 0 && !a.Entity.Hidden &&
                                Vector3.Distance(point, a.transform.position) <= weapon.Radius + Mathf.Max(a.Definition.Radius, a.Definition.Height * .5f))
                            .OrderBy(a => Vector3.Distance(point, a.transform.position)).Take(weapon.Targets).Select(a => a.Entity.Id).ToArray();
                        ProjectileImpacted?.Invoke(new ProjectileImpact(update.Mode, update.Slot, point, targets));
                    }
                    projectiles.Remove(key);
                }, ReportCombatContentFailure, volume);
            }
            catch (Exception failure)
            {
                projectiles.Remove(key); Destroy(root); ReportCombatContentFailure(failure.Message);
                return;
            }

            try
            {
                var origin = actor.GetComponentInChildren<NativeAvatarPreview>()?.FindWeaponLink(bullet.FireLink);
                Vector3 muzzle = origin ? origin.position : source;
                var equipment = actor.GetComponent<NetworkEntityView>()?.Entity.Character?.Equipment;
                int item = owner == projectilePlayerId ? equippedWeaponId
                    : equipment is { Length: > 0 } ? equipment[0].ItemId : 0;
                NativeCombatEffect.PlayAttackSound(ownedRoot.transform, WorldWeaponCatalog.Load().Find(item) ?? weapon,
                    update.Charged, muzzle, volume, local: owner == projectilePlayerId);
                NativeCombatEffect.PresentBullet(ownedRoot.transform, bullet, muzzle, target, View, volume, fly: false);
            }
            catch (Exception failure) { Replicas?.ContentFailure("Weapon launch " + weapon.Id + ": " + failure.Message); }
        }
        void ReportCombatContentFailure(string message) { error = "Native weapon effect: " + message; Debug.LogError(error); }
    }

    public sealed class NetworkProjectileMotor : MonoBehaviour
    {
        const float GrenadeGravity = 9.8f;
        internal const float GrenadeCollisionRadius = .2f;
        readonly RaycastHit[] traceHits = new RaycastHit[16];
        WorldWeaponDefinition weapon; WorldBulletDefinition bullet; Camera viewCamera;
        Vector3 target, velocity; float age, volume; bool done; int mode; Action<Vector3> impact; Action<string> failure;
#if UNITY_EDITOR || DEBUG
        internal event Action<RaycastHit, Vector3> Bounced;
#endif
        public void Initialize(Vector3 source, Vector3 destination, int targetMode, WorldWeaponDefinition definition, WorldBulletDefinition projectile, Camera view, Action<Vector3> landed, Action<string> failed, float effectsVolume = 1)
        {
            weapon = definition; bullet = projectile; viewCamera = view; mode = targetMode; target = destination; impact = landed; failure = failed; volume = effectsVolume;
            transform.position = source; velocity = InitialVelocity(source, destination, mode, weapon);
            if (velocity.sqrMagnitude > 0) transform.rotation = Quaternion.LookRotation(velocity);
            NativeCombatEffect.Spawn(transform, bullet.Particle, bullet.Scale, true, viewCamera, -1);
        }
        void Update()
        {
            if (done) return;
            float delta = Mathf.Min(Time.deltaTime, weapon.Duration - age);
            age += delta;
            if (mode == 6)
                while (delta > 0 && !done)
                {
                    float step = Mathf.Min(delta, 1f / 60);
                    AdvanceGrenade(step);
                    delta -= step;
                }
            else AdvanceRocket(delta);
            if (age >= weapon.Duration) Detonate();
        }

        void AdvanceRocket(float delta)
        {
            var next = Vector3.MoveTowards(transform.position, target, weapon.Range * delta);
            if (Trace(transform.position, next, traceHits, out var hit))
            {
                transform.position = hit.point;
                Detonate();
                return;
            }
            transform.position = next;
            if ((next - target).sqrMagnitude < .0001f) Detonate();
        }

        void AdvanceGrenade(float delta)
        {
            var start = transform.position;
            var next = GrenadePosition(start, velocity, delta);
            if (!Trace(start, next, traceHits, out var hit, GrenadeCollisionRadius))
            {
                transform.position = next;
                velocity += Vector3.down * (GrenadeGravity * delta);
                return;
            }
            transform.position = Vector3.MoveTowards(start, next, hit.distance);
            if (hit.collider.GetComponentInParent<NetworkEntityView>())
            {
                Detonate();
                return;
            }
            float timeToHit = delta * hit.distance / Vector3.Distance(start, next);
            velocity += Vector3.down * (GrenadeGravity * timeToHit);
            var horizontal = Vector3.ProjectOnPlane(velocity, Vector3.up);
            var deflected = (horizontal.normalized + Vector3.ProjectOnPlane(hit.normal, Vector3.up)).normalized;
            velocity = deflected * horizontal.magnitude + Vector3.up * (hit.normal.y * Mathf.Abs(velocity.y) * .8f);
            transform.position += hit.normal * .001f;
#if UNITY_EDITOR || DEBUG
            Bounced?.Invoke(hit, velocity);
#endif
        }

        internal static Vector3 GrenadePosition(Vector3 start, Vector3 velocity, float elapsed) =>
            start + elapsed * velocity + Vector3.down * (.5f * GrenadeGravity * elapsed * elapsed);

        internal static Vector3 InitialVelocity(Vector3 start, Vector3 target, int mode, WorldWeaponDefinition weapon)
        {
            var initial = (target - start).normalized * weapon.Range;
            if (mode == 6) initial.y += weapon.GrenadeVerticalSpeed;
            return initial;
        }

        internal static bool Trace(Vector3 start, Vector3 end, RaycastHit[] buffer, out RaycastHit nearest, float radius = 0)
        {
            nearest = default;
            var step = end - start;
            float distance = step.magnitude;
            if (distance < .00001f) return false;
            var ray = new Ray(start, step / distance);
            const int layers = ~(1 << 31);
            int count = radius > 0
                ? Physics.SphereCastNonAlloc(ray, radius, buffer, distance, layers, QueryTriggerInteraction.Collide)
                : Physics.RaycastNonAlloc(ray, buffer, distance, layers, QueryTriggerInteraction.Collide);
            if (count == buffer.Length)
            {
                buffer = radius > 0
                    ? Physics.SphereCastAll(ray, radius, distance, layers, QueryTriggerInteraction.Collide)
                    : Physics.RaycastAll(ray, distance, layers, QueryTriggerInteraction.Collide);
                count = buffer.Length;
            }
            float closest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = buffer[i];
                if (hit.distance >= closest || hit.collider.GetComponentInParent<CharacterController>()) continue;
                var entity = hit.collider.GetComponentInParent<NetworkEntityView>();
                if (entity && (entity.Entity.Kind == WorldEntityKind.Player || !entity.Hostile || entity.Entity.Hidden || entity.Entity.Hp <= 0)) continue;
                if (!entity && hit.collider.isTrigger) continue;
                nearest = hit;
                closest = hit.distance;
            }
            return nearest.collider;
        }
        void Detonate()
        {
            if (done) return; done = true;
            var point = transform.position;
            if (bullet.Impact > 0)
                try { NativeCombatEffect.Spawn(transform.parent, bullet.Impact, bullet.ImpactScale, false, viewCamera, Mathf.Max(1, bullet.Lifetime), point); }
                catch (Exception error) { failure?.Invoke(error.Message); }
            try { NativeCombatEffect.PlayImpactSound(transform.parent, bullet.ImpactSound, point, volume); }
            catch (Exception error) { failure?.Invoke(error.Message); }
            impact?.Invoke(point); Destroy(gameObject);
        }
        public void AcknowledgeImpact() { impact = null; Detonate(); }
    }

    public sealed class NativeCombatEffect : MonoBehaviour
    {
        TutorialEffectAssets assets;
        WorldBulletDefinition flight;
        Vector3 flightStart, flightEnd;
        Camera flightView;
        float flightAge, flightVolume;
        bool flightImpact;

        // NpcAnimation.SetStandMotion uses BulletTable row 154 for the fourth idle.
        // This is a cosmetic ground hit with no combat target or damage.
        internal static readonly WorldBulletDefinition IdleSplash = new WorldBulletDefinition
        {
            Id = 154, Fire = -1, FireLink = "pollution", Particle = 743, Scale = 1.5f,
            Impact = 800, ImpactScale = 2.1f, Lifetime = .5f
        };

        internal static void PresentIdleSplash(Transform parent, Transform actor, float radius, float height, Camera view)
        {
            var origin = actor.position + actor.forward * (radius * 3) + Vector3.up * (height * 2);
            if (!Physics.Raycast(origin, Vector3.down, out var hit, height * 2 + 10, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore)) return;
            var link = FindLink(actor, IdleSplash.FireLink);
            var source = link ? link.position : actor.position + Vector3.up * height * .5f;
            // Keep the horizontal goo card above the same surface the ray just hit.
            PresentBullet(parent, IdleSplash, source, hit.point + hit.normal * .025f, view, 0);
        }

        internal static Transform FindLink(Transform root, string name) =>
            root && !string.IsNullOrEmpty(name) ? root.GetComponentsInChildren<Transform>(true).FirstOrDefault(node => node.name == name) : null;

        internal static void PlayAttackSound(Transform parent, WorldWeaponDefinition weapon, bool charged, Vector3 origin, float volume, bool local)
        {
            var cues = weapon.Sounds(charged);
            if (cues.Count != 0) PlayCombatSound(parent, cues[UnityEngine.Random.Range(0, cues.Count)], origin, volume, local);
        }

        internal static void PresentLocalAttack(Transform parent, WorldWeaponDefinition weapon, bool charged,
            WorldBulletDefinition bullet, Vector3 origin, Transform target, Vector3 contact, Camera view, float gain, bool hit = true)
        {
            // Centre links lie inside the mesh. Keep the surface point picked by the reticle.
            var link = target && !string.Equals(bullet?.ImpactLink, "center", StringComparison.OrdinalIgnoreCase)
                ? FindLink(target, bullet?.ImpactLink) : null;
            PlayAttackSound(parent, weapon, charged, origin, gain, local: true);
            PresentBullet(parent, bullet, origin, link ? link.position : contact, view, gain, impact: hit);
        }

        // Warheads retain their server-authorized motor. Other weapon effects are visual only.
        internal static void PresentBullet(Transform parent, WorldBulletDefinition bullet, Vector3 source,
            Vector3? destination, Camera view, float volume, bool fly = true, bool impact = true)
        {
            if (bullet == null) return;
            var heading = destination.GetValueOrDefault(source) - source;
            var rotation = heading.sqrMagnitude > .0001f ? Quaternion.LookRotation(heading) : Quaternion.identity;
            if (bullet.Fire > 0)
            {
                var flash = Spawn(parent, bullet.Fire, bullet.FireScale, false, view, 1, source);
                flash.transform.rotation = rotation;
            }
            if (!fly || !destination.HasValue) return;
            if (bullet.Particle <= 0)
            {
                if (impact) FinishVisualImpact(parent, bullet, destination.Value, view, volume);
                return;
            }
            var visual = Spawn(parent, bullet.Particle, bullet.Scale, true, view, -1, source);
            visual.transform.rotation = rotation;
            var motor = visual.GetComponent<NativeCombatEffect>();
            motor.flight = bullet;
            motor.flightStart = source;
            motor.flightEnd = destination.Value;
            motor.flightView = view;
            motor.flightVolume = volume;
            motor.flightImpact = impact;
        }

        static void FinishVisualImpact(Transform parent, WorldBulletDefinition bullet, Vector3 position, Camera view, float volume)
        {
            if (bullet.Impact > 0)
                Spawn(parent, bullet.Impact, bullet.ImpactScale, false, view, Mathf.Max(1, bullet.Lifetime), position);
            PlayImpactSound(parent, bullet.ImpactSound, position, volume);
        }

        void Update()
        {
            if (flight == null) return;
            flightAge += Time.deltaTime;
            float progress = Mathf.Clamp01(flightAge / Mathf.Max(.05f, flight.Lifetime));
            transform.position = Vector3.Lerp(flightStart, flightEnd, progress);
            if (progress < 1) return;
            var bullet = flight;
            flight = null;
            try { if (flightImpact) FinishVisualImpact(transform.parent, bullet, flightEnd, flightView, flightVolume); }
            catch (Exception error) { Debug.LogWarning("Weapon impact presentation: " + error.Message, this); }
            finally { Destroy(gameObject); }
        }

        internal static string CombatAudioAddress(string cue)
        {
            string name = (cue ?? "").Trim(' ', '\'', '"');
            if (name.Length == 0 || name.All(c => c == '.') || name.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
            if (name.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase))
                name = System.IO.Path.GetFileNameWithoutExtension(name);
            return "audio/sfx/combat/" + name.Replace('-', '_').ToLowerInvariant();
        }
        internal static void PlayImpactSound(Transform parent, string cue, Vector3 position, float volume) =>
            PlayCombatSound(parent, cue, position, volume, local: false);

        static void PlayCombatSound(Transform parent, string cue, Vector3 position, float volume, bool local)
        {
            if (volume <= 0) return;
            string address = CombatAudioAddress(cue);
            if (address == null) return;
            var clip = ContentAssets.Load<AudioClip>(address);
            if (!clip) throw new InvalidOperationException("Missing weapon sound " + cue);
            var root = new GameObject("Native weapon sound " + cue); root.transform.SetParent(parent, false); root.transform.position = position;
            var source = root.AddComponent<AudioSource>();
            source.clip = clip;
            // The listener rides the third-person camera. Zoom must not attenuate the player's own shot.
            source.spatialBlend = local ? 0 : 1;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.maxDistance = 40;
            source.volume = volume;
            source.Play();
            Destroy(root, clip.length);
        }
        internal static GameObject Spawn(Transform parent, int id, float scale, bool projectile, Camera view, float lifetime, Vector3? position = null)
        {
            var assets = TutorialEffectAssets.Load(id, null, projectile, true, defaultModel:true);
            return Spawn(parent, assets, id, scale, view, lifetime, position);
        }
        internal static GameObject Spawn(Transform parent, NativeEffectDefinition definition, Camera view, Vector3? position, float scale = 1)
        {
            var assets = TutorialEffectAssets.FromDefinition(definition, worldShader: true, defaultModel: true);
            return Spawn(parent, assets, definition.Id, scale, view, -1, position);
        }
        static GameObject Spawn(Transform parent, TutorialEffectAssets assets, int id, float scale, Camera view, float lifetime, Vector3? position)
        {
            var root = new GameObject("Native combat ES" + id); root.transform.SetParent(parent, false);
            if (position.HasValue) root.transform.position = position.Value;
            root.AddComponent<NativeCombatEffect>().assets = assets;
            // Particle and trail dimensions already use effectScale.
            try { root.AddComponent<TutorialEffectPlayback>().Initialize(assets, scale, view, true, pickup: id is 15 or 391); }
            catch { if (Application.isPlaying) Destroy(root); else DestroyImmediate(root); throw; }
            if (lifetime > 0) Destroy(root, lifetime);
            return root;
        }
        void OnDestroy() { assets?.Dispose(); assets = null; }
    }
}

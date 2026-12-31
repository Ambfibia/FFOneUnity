using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.Network;
using FFOne.Tutorial;
using UnityEngine;
using UnityEngine.Rendering;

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
    // cnAvatarAttack draws a scrolling, additive strip in world space. Its last
    // vertices meet at the first collision, so walls occlude the preview too.
    internal sealed class GrenadeAimArc : IDisposable
    {
        internal const int PointCount = 50;
        readonly LineRenderer line;
        readonly Material material;
        readonly Texture2D texture;

        internal GrenadeAimArc(Transform parent)
        {
            var shader = ContentAssets.Load<Shader>("ffone/9313a38e461f5e448b11fa1f512b6a82");
            var source = ContentAssets.Load<Texture2D>("ui/en/gameplay/aiming/grenade-line");
            if (!shader || !source) throw new InvalidOperationException("Missing grenade arc shader or texture.");
            // The published UI texture is clamped and has no CPU copy in the player.
            texture = new Texture2D(source.width, source.height, source.format, source.mipmapCount, !source.isDataSRGB)
            {
                name = "Grenade arc strip", filterMode = source.filterMode,
                wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp
            };
            texture.Apply(false, true);
            Graphics.CopyTexture(source, texture);
            material = new Material(shader)
            {
                name = "Grenade arc", mainTexture = texture, mainTextureScale = new Vector2(35, 1),
                renderQueue = (int)RenderQueue.Transparent
            };
            material.SetVector("_Color", new Vector4(0, 0, 0, 1));
            material.SetVector("_Emission", new Vector4(.75f, .75f, .75f, 1));
            material.SetFloat("_SrcBlend", (float)BlendMode.One);
            material.SetFloat("_DstBlend", (float)BlendMode.One);
            material.SetFloat("_ZWrite", 0);
            material.SetFloat("_Cull", (float)CullMode.Off);
            line = new GameObject("Grenade arc").AddComponent<LineRenderer>();
            line.transform.SetParent(parent, false);
            line.sharedMaterial = material;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            line.positionCount = PointCount;
            line.useWorldSpace = true;
            line.startWidth = line.endWidth = .075f;
            line.startColor = new Color(1, 1, 1, .095f);
            line.endColor = Color.white;
        }

        internal void Show(Vector3[] points)
        {
            material.mainTextureOffset = new Vector2(-2.5f * Time.time, 0);
            line.SetPositions(points);
            line.enabled = true;
        }

        internal void Hide() => line.enabled = false;

        public void Dispose()
        {
            if (line) UnityEngine.Object.Destroy(line.gameObject);
            UnityEngine.Object.Destroy(material);
            UnityEngine.Object.Destroy(texture);
        }
    }

    public sealed partial class NetworkWorldController
    {
        readonly Dictionary<(int player, int slot), NetworkProjectileMotor> projectiles = new();
        GrenadeAimArc grenadeArc;

        internal void SetGrenadeAim(Vector3[] points)
        {
            if (points == null) grenadeArc?.Hide();
            else (grenadeArc ??= new GrenadeAimArc(ownedRoot.transform)).Show(points);
        }

        public event Action<ProjectileImpact> ProjectileImpacted;
        public int ProjectileCount => projectiles.Count;
        int projectilePlayerId;
        internal void PresentWeaponAttack(WorldWeaponDefinition weapon, int battery, NetworkEntityView target, Vector3? contact, int[] targets)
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
                    : hit ? contact.Value : SecretCamera ? start + Player.forward * weapon.Range :
                    View.transform.position + View.transform.forward *
                        (Vector3.Distance(View.transform.position, start) + weapon.Range);
                float gain = FFOne.UI.FrontendController.AudioGain(Preferences, "effects");
                NativeCombatEffect.PresentLocalAttack(avatar, ownedRoot.transform, weapon, charged, bullet,
                    muzzle, start, target ? target.transform : null, end, View, gain, hit);
                // The primary reticle comes first. Reuse the sent list even if the cone changes.
                for (int i = 1; targets != null && i < targets.Length; ++i)
                {
                    var other = Replicas.FindActor(WorldEntityKind.Npc, targets[i]);
                    if (!other) continue;
                    var point = other.transform.position + Vector3.up * (other.Definition?.Height * .5f ?? .8f);
                    NativeCombatEffect.PresentShot(avatar, ownedRoot.transform, bullet, muzzle, start,
                        other.transform, point, View, gain, hit: true, flash: false);
                }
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
            grenadeArc?.Dispose();
            grenadeArc = null;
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
            var actor = owner == projectilePlayerId ? Player : Replicas.FindActor(WorldEntityKind.Player, owner)?.transform;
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
                var peer = owner == projectilePlayerId ? null : Replicas.FindActor(WorldEntityKind.Player, owner);
                var shooter = peer ? peer.Avatar : avatar;
                var origin = shooter?.FindWeaponLink(bullet.FireLink);
                Vector3 muzzle = origin ? origin.position : source;
                var equipment = peer?.Entity.Character?.Equipment;
                int item = owner == projectilePlayerId ? equippedWeaponId
                    : equipment is { Length: > 0 } ? equipment[0].ItemId : 0;
                // A grenade carries the family marker 1. A rocket carries its own item ID.
                var equipped = WorldWeaponCatalog.Load().Find(item);
                var firingWeapon = update.Mode == 6 && equipped?.Mode == 6 ? equipped : weapon;
                if (update.Mode == 6 && equipped?.Mode == 6 && shooter)
                    motor.SetThrownModel(shooter.WeaponModel);
                NativeCombatEffect.QueueAttackSound(shooter, ownedRoot.transform, firingWeapon, update.Charged,
                    muzzle, volume, local: owner == projectilePlayerId, listener: Player);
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
        GameObject projectileModel;
        List<Material> thrownMaterials;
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
            var effect = NativeCombatEffect.Spawn(transform, bullet.Particle, bullet.Scale, true, viewCamera, -1);
            if (mode == 6 && effect && effect.TryGetComponent<TutorialEffectPlayback>(out var playback))
                projectileModel = playback.Model;
        }

        internal void SetThrownModel(GameObject item)
        {
            if (!item || !projectileModel || thrownMaterials != null) return;
            // ES31 supplies the trail for all grenades. Its generic mesh has
            // different UVs, so take both geometry and paint from the hand.
            var copy = Instantiate(item, transform, false);
            var renderers = copy.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) { Destroy(copy); return; }
            var bounds = renderers[0].bounds;
            thrownMaterials = new List<Material>();
            foreach (var renderer in renderers)
            {
                renderer.enabled = true;
                renderer.forceRenderingOff = false;
                // Changing equipment may release the original materials before impact.
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; ++i)
                    if (materials[i]) thrownMaterials.Add(materials[i] = new Material(materials[i]));
                renderer.sharedMaterials = materials;
                bounds.Encapsulate(renderer.bounds);
            }
            copy.transform.position += transform.position - bounds.center;
            projectileModel.SetActive(false);
        }

        void OnDestroy()
        {
            if (thrownMaterials == null) return;
            foreach (var material in thrownMaterials)
                if (Application.isPlaying) Destroy(material); else DestroyImmediate(material);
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

        internal static Vector3 AssistedDirection(Vector3 delta, WorldWeaponDefinition weapon)
        {
            if (weapon.Mode != 6) return Vector3.ClampMagnitude(delta / weapon.Range, 1);
            // Grenade launch adds a fixed upward impulse after normalizing the
            // requested direction. Refine flight time with the resulting arc.
            Vector3 aim = delta;
            for (int i = 0; i < 5; i++)
            {
                float t = Mathf.Min(weapon.Duration, aim.magnitude / weapon.Range);
                aim.y = delta.y + (.5f * GrenadeGravity * t - weapon.GrenadeVerticalSpeed) * t;
            }
            return aim.normalized;
        }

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
        Vector3 flightEnd, targetOffset;
        Transform flightTarget;
        Camera flightView;
        float flightAge, flightVolume;
        bool flightImpact, followTarget;
        float impactMultiplier;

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
            root && !string.IsNullOrEmpty(name) ? root.GetComponentsInChildren<Transform>(true)
                .FirstOrDefault(node => string.Equals(node.name, name, StringComparison.OrdinalIgnoreCase)) : null;

        internal static void PresentNpcAttack(Transform parent, Transform attacker, float height, Transform target,
            float targetHeight, WorldBulletDefinition bullet, Camera view, float gain, bool flash = true)
        {
            if (bullet == null) return;
            var muzzle = FindLink(attacker, bullet.FireLink);
            var socket = FindLink(target, bullet.ImpactLink);
            var source = muzzle ? muzzle.position : attacker.position + Vector3.up * (height * .5f);
            var contact = socket ? socket.position : target.position + Vector3.up * targetHeight;
            PresentBullet(parent, bullet, source, contact, view, gain, target: socket ? socket : target, flash: flash);
        }

        // SoundUtil.IsPlayable measures from the listening player when one exists.
        internal static bool InAvatarSoundRange(Transform listener, Vector3 source) =>
            listener && (source - listener.position).sqrMagnitude < 18 * 18;

        internal static void QueueAttackSound(NativeAvatarPreview avatar, Transform parent, WorldWeaponDefinition weapon,
            bool charged, Vector3 origin, float volume, bool local, Transform listener = null)
        {
            if (volume <= 0 || weapon == null) return;
            var cues = weapon.Sounds(charged);
            if (cues.Count == 0) return;
            var animation = avatar ? avatar.PlayerAnimation : null;
            void Play()
            {
                if (!parent || !parent.gameObject.activeInHierarchy) return;
                var position = !local && avatar ? avatar.transform.position : origin;
                if (!local && !InAvatarSoundRange(listener, position)) return;
                var cue = cues[UnityEngine.Random.Range(0, cues.Count)];
                PlayCombatSound(parent, cue, position, volume, local, UnityEngine.Random.Range(.9f, 1.1f));
            }
            if (animation) animation.QueueWeaponSound(Play);
            else Play();
        }

        internal static void PresentLocalAttack(NativeAvatarPreview avatar, Transform parent, WorldWeaponDefinition weapon, bool charged,
            WorldBulletDefinition bullet, Transform muzzle, Vector3 origin, Transform target, Vector3 contact, Camera view, float gain, bool hit = true)
        {
            QueueAttackSound(avatar, parent, weapon, charged, muzzle ? muzzle.position : origin, gain, local: true);
            PresentShot(avatar, parent, bullet, muzzle, origin, target, contact, view, gain, hit, flash: true);
        }

        internal static void PresentShot(NativeAvatarPreview avatar, Transform parent, WorldBulletDefinition bullet,
            Transform muzzle, Vector3 origin, Transform target, Vector3 contact, Camera view, float gain, bool hit, bool flash)
        {
            if (bullet == null) return;
            // Centre links lie inside the mesh. Keep the surface point picked by the reticle.
            var link = target && !string.Equals(bullet?.ImpactLink, "center", StringComparison.OrdinalIgnoreCase)
                ? FindLink(target, bullet?.ImpactLink) : null;
            Transform anchor = link ? link : target;
            bool tracking = anchor;
            Vector3 offset = target && !link ? contact - target.position : Vector3.zero;
            Vector3 sourceOffset = avatar ? origin - avatar.transform.position : Vector3.zero;
            void Launch()
            {
                if (!parent || !parent.gameObject.activeInHierarchy || tracking && !anchor) return;
                // Re-sample the character centre as well as the muzzle after the hidden interval.
                var source = muzzle ? muzzle.position : avatar ? avatar.transform.position + sourceOffset : origin;
                PresentBullet(parent, bullet, source, anchor ? anchor.position + offset : contact,
                    view, gain, impact: hit, target: anchor, flash: flash, impactScale: 1.3f);
            }
            if (bullet.HideTime > 0 && avatar && avatar.isActiveAndEnabled)
                avatar.StartCoroutine(DelayedLaunch(bullet.HideTime, Launch));
            else Launch();
        }

        static System.Collections.IEnumerator DelayedLaunch(float seconds, Action launch)
        {
            yield return new WaitForSeconds(seconds);
            try { launch(); }
            catch (Exception e) { Debug.LogWarning("Weapon launch: " + e.Message); }
        }

        // Warheads retain their server-authorized motor. Other weapon effects are visual only.
        internal static void PresentBullet(Transform parent, WorldBulletDefinition bullet, Vector3 source,
            Vector3? destination, Camera view, float volume, bool fly = true, bool impact = true,
            Transform target = null, bool flash = true, float impactScale = 1)
        {
            if (bullet == null) return;
            var heading = destination.GetValueOrDefault(source) - source;
            var rotation = heading.sqrMagnitude > .0001f ? Quaternion.LookRotation(heading) : Quaternion.identity;
            if (flash && bullet.Fire > 0)
            {
                var muzzleFlash = Spawn(parent, bullet.Fire, bullet.FireScale, false, view, 1, source);
                muzzleFlash.transform.rotation = rotation;
            }
            if (!fly || !destination.HasValue) return;
            if (bullet.Particle <= 0 || bullet.Lifetime <= 0)
            {
                if (impact) FinishVisualImpact(parent, bullet, destination.Value, view, volume, impactScale, rotation);
                return;
            }
            var visual = Spawn(parent, bullet.Particle, bullet.Scale, true, view, -1, source);
            visual.transform.rotation = rotation;
            var motor = visual.GetComponent<NativeCombatEffect>();
            motor.flight = bullet;
            motor.flightEnd = destination.Value;
            motor.flightTarget = target;
            motor.followTarget = target;
            if (target) motor.targetOffset = destination.Value - target.position;
            motor.impactMultiplier = impactScale;
            motor.flightView = view;
            motor.flightVolume = volume;
            motor.flightImpact = impact;
        }

        static void FinishVisualImpact(Transform parent, WorldBulletDefinition bullet, Vector3 position, Camera view,
            float volume, float scale, Quaternion facing)
        {
            if (bullet.Impact > 0)
            {
                var effect = Spawn(parent, bullet.Impact, bullet.ImpactScale * scale, false, view, Mathf.Max(1, bullet.Lifetime), position);
                if (bullet != IdleSplash) effect.transform.rotation = facing;
            }
            PlayImpactSound(parent, bullet.ImpactSound, position, volume);
        }

        void Update()
        {
            if (flight == null) return;
            if (followTarget)
            {
                if (!flightTarget) { Destroy(gameObject); return; }
                flightEnd = flightTarget.position + targetOffset;
            }
            var heading = flightEnd - transform.position;
            if (heading.sqrMagnitude > .000001f) transform.rotation = Quaternion.LookRotation(heading);
            transform.position = Vector3.Lerp(transform.position, flightEnd, Time.deltaTime / (flight.Lifetime - flightAge));
            flightAge += Time.deltaTime;
            if (flightAge < flight.Lifetime) return;
            var bullet = flight;
            flight = null;
            try { if (flightImpact) FinishVisualImpact(transform.parent, bullet, flightEnd, flightView, flightVolume, impactMultiplier, transform.rotation); }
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

        static void PlayCombatSound(Transform parent, string cue, Vector3 position, float volume, bool local, float pitch = 1)
        {
            if (volume <= 0) return;
            string address = CombatAudioAddress(cue);
            if (address == null) return;
            var clip = ContentAssets.Load<AudioClip>(address);
            if (!clip) throw new InvalidOperationException("Missing weapon sound " + cue);
            PlayWorldSound(parent, "Native weapon sound " + cue, clip, position, volume, local, pitch);
        }

        internal static void PlayWorldSound(Transform parent, string name, AudioClip clip, Vector3 position,
            float volume, bool local, float pitch)
        {
            var root = new GameObject(name);
            root.transform.SetParent(parent, false);
            root.transform.position = position;
            var source = GameAudio.AddSource(root);
            source.clip = clip;
            // The listener rides the third-person camera. Zoom must not attenuate the player's own shot.
            source.spatialBlend = local ? 0 : 1;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.maxDistance = 40;
            source.volume = volume;
            source.pitch = pitch;
            source.Play();
            Destroy(root, clip.length / pitch);
        }
        internal static GameObject SpawnWarp(Transform player, Camera view)
        {
            // The tutorial flash originates inside the avatar and uses an overlay material.
            var assets = TutorialEffectAssets.Load(TutorialEffectPlayback.WarpEffect, null);
            return Spawn(player, assets, assets.Id, 1, view, -1, null);
        }

        internal static GameObject Spawn(Transform parent, int id, float scale, bool projectile, Camera view, float lifetime, Vector3? position = null)
        {
            var assets = TutorialEffectAssets.Load(id, null, projectile, true, defaultModel:true);
            return Spawn(parent, assets, id, scale, view, lifetime, position);
        }
        internal static GameObject Spawn(Transform parent, TutorialEffectPlayback definition, Camera view, Vector3? position, float scale = 1)
        {
            var assets = TutorialEffectAssets.FromDefinition(definition, worldShader: true, defaultModel: true);
            return Spawn(parent, assets, definition.Id, scale, view, -1, position);
        }
        static GameObject Spawn(Transform parent, TutorialEffectAssets assets, int id, float scale, Camera view, float lifetime, Vector3? position)
        {
            var playback = assets.Instantiate(parent);
            var root = playback.gameObject;
            root.name = "Native combat ES" + id;
            if (position.HasValue) root.transform.position = position.Value;
            root.AddComponent<NativeCombatEffect>().assets = assets;
            // Particle and trail dimensions already use effectScale.
            try { playback.Initialize(assets, scale, view, true, pickup: id is 15 or 391); }
            catch { if (Application.isPlaying) Destroy(root); else DestroyImmediate(root); throw; }
            if (lifetime > 0) Destroy(root, lifetime);
            return root;
        }
        void OnDestroy() { assets?.Dispose(); assets = null; }
    }
}

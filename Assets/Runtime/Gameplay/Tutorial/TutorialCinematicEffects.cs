using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.World;
using UnityEngine;

namespace FFOne.Tutorial
{
    /// <summary>Exact tutorial ES identity, attachment and lifetime adapter.</summary>
    public sealed class TutorialCinematicEffects : MonoBehaviour
    {
        static readonly int[] EffectIds = { 3, 4, 10, 21, 38, 50, 372, 503, 530, 566, 592, 593,
            547, 548, 668, 705, 734, 736, 737, 739, 740, 741, 742, 750, 751, 767, 768, 769, 771 };
        static readonly int[] PreparedEffectIds = EffectIds.Concat(TutorialOniProjectile.EffectIds).Concat(new[] { 366, 710, 865, 866 }).ToArray();
        static readonly int[] AnimationEffectIds = { 3, 4, 21, 38, 50, 503, 530, 547, 548, 566, 592, 593, 734, 736, 737, 751, 768, 769 };
        public int RootAnimationEffectsPlayed { get; private set; }
        public int NativeProjectileTrailsSpawned { get; private set; }
        readonly Dictionary<int, TutorialEffectAssets> assets = new Dictionary<int, TutorialEffectAssets>();
        readonly List<(GameObject Instance, bool Tracked, string Name)> instances = new();
        Camera view;

        public static System.Threading.Tasks.Task PreloadAnimationEffectsAsync(System.Threading.CancellationToken cancellation)
            => System.Threading.Tasks.Task.WhenAll(AnimationEffectIds.Select(id => TutorialEffectAssets.PreloadAsync(id, cancellation))
                .Append(FFOne.Content.ContentAssets.GetAsync<Shader>("World/Particle", cancellation)));

        public static System.Threading.Tasks.Task PreloadAllAsync(System.Threading.CancellationToken cancellation)
            => System.Threading.Tasks.Task.WhenAll(PreparedEffectIds
                .Select(id => TutorialEffectAssets.PreloadAsync(id, cancellation))
                .Append(FFOne.Content.ContentAssets.GetAsync<Shader>("World/Particle", cancellation)));

        public async System.Threading.Tasks.Task PrepareAllAsync(System.Threading.CancellationToken cancellation)
        {
            foreach (int id in PreparedEffectIds)
            {
                cancellation.ThrowIfCancellationRequested();
                Preload(id);
                assets[id].PrepareRendering();
                await System.Threading.Tasks.Task.Yield();
            }
        }

        public void Initialize(Camera camera) => view = camera;

        internal void PresentMobAttack(TutorialActor attacker, Transform player, WorldBulletDefinition bullet, float volume)
        {
            NativeCombatEffect.PresentNpcAttack(transform, attacker.transform, attacker.Height, player, .8f, bullet, view, volume);
        }

        public static IEnumerable<string> RequiredNativePaths()
        {
            foreach (int id in EffectIds)
            {
                yield return "map/shared/effects/es" + id + ".closure.json";
                string model = ModelPath(id);
                // ES768 is recovered directly into this Unity project's editable
                // publication; the accepted native tree has no model carrier.
                if (model != null && id != 768) yield return model + ".glb";
            }
            foreach (int id in TutorialOniProjectile.EffectIds)
            {
                yield return "map/shared/projectiles/effects/es" + id + ".closure.json";
                yield return ModelPath(id) + ".glb";
            }
        }
        internal static string ModelPath(int id) => id switch {
            15 => "map/shared/projectiles/effects/models/es15/tail1",
            391 => "map/shared/projectiles/effects/models/es391/tail2",
            668 => "map/shared/effects/models/es668/patrol_elena7",
            705 => "map/shared/effects/models/es705/nano_get",
            547 => "map/shared/effects/models/es547/f_buttercup_corruptak",
            548 => "map/shared/effects/models/es548/f_buttercup_megatak",
            734 => "map/shared/effects/models/es734/T_pistol",
            736 => "map/shared/effects/models/es736/t_bubbles",
            739 => "map/shared/effects/models/es739/Tutorial_dexterhologram",
            740 => "map/shared/effects/models/es740/m_inven",
            741 => "map/shared/effects/models/es741/Tutorial_dexterhologram_1",
            742 => "map/shared/effects/models/es742/T_electric gun",
            751 => "map/shared/effects/models/es751/npc_samuraijack_event_eff",
            768 => "map/shared/effects/models/es768/EP_DL_Scamper_tail",
            771 => "map/shared/effects/models/es771/tutorialstone",
            _ => null
        };

        public void Preload(int id)
        {
            bool animationEffect = AnimationEffectIds.Contains(id);
            if (!assets.ContainsKey(id)) assets.Add(id, TutorialEffectAssets.Load(id, ModelPath(id), id == 15 || id == 391,
                worldShader: animationEffect, defaultModel: id is 710 or 865 or 866));
        }
        public GameObject Spawn(int id, Vector3 location, float scale = 1, bool track = false, string instanceName = null)
        {
            Preload(id);
            var playback = assets[id].Instantiate(transform);
            var root = playback.gameObject;
            root.name = instanceName ?? "Tutorial effect " + id;
            root.transform.position = location;
            root.transform.localScale = Vector3.one * scale;
            try { playback.Initialize(assets[id], scale, view, pickup: id is 15 or 391); }
            catch { TutorialEffectAssets.Release(root); throw; }
            // One-shots and projectiles can destroy themselves between animation events.
            instances.RemoveAll(entry => !entry.Instance);
            if (instanceName != null) DestroyNamed(instanceName);
            instances.Add((root, track, instanceName));
            return root;
        }
        public void AttachAnimationEffect(Transform model, string parameter)
        {
            int separator = parameter?.IndexOf(':') ?? -1;
            if (separator <= 0 || !int.TryParse(parameter.Substring(0, separator), out int id) || !EffectIds.Contains(id))
                throw new InvalidOperationException("Unsupported tutorial animation effect: " + parameter);
            string node = parameter.Substring(separator + 1);
            var bone = model.GetComponentsInChildren<Transform>(true).SingleOrDefault(t => t.name == node);
            if (!bone) throw new InvalidOperationException("Tutorial animation effect bone is absent: " + node);
            var instance = Spawn(id, bone.position, track: true);
            instance.transform.SetParent(bone, true);
            // AnimationEventHandler.PlayCharacterEffect supplies this basis
            // whenever tag_p resolves a named attachment node.
            instance.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.Euler(90, 0, 0));
        }
        public void AttachRootAnimationEffect(Transform model, int id)
        {
            if (!AnimationEffectIds.Contains(id)) throw new InvalidOperationException("Unsupported root animation effect: " + id);
            var instance = Spawn(id, model.position, track: true);
            instance.transform.SetParent(model, true);
            instance.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            RootAnimationEffectsPlayed++;
        }
        public void DestroyNamed(string instanceName)
        {
            if (instanceName == null) return;
            for (int i = 0; i < instances.Count; i++)
            {
                if (instances[i].Name != instanceName) continue;
                TutorialEffectAssets.Release(instances[i].Instance);
                instances.RemoveAt(i);
                return;
            }
        }
        public void ClearTracked()
        {
            for (int i = instances.Count - 1; i >= 0; i--)
            {
                if (!instances[i].Tracked && instances[i].Instance) continue;
                TutorialEffectAssets.Release(instances[i].Instance);
                instances.RemoveAt(i);
            }
        }
        public void ClearAll()
        {
            foreach (var entry in instances) TutorialEffectAssets.Release(entry.Instance);
            instances.Clear();
        }
        internal GameObject PresentNanoMissionAccent(Transform player)
        {
            var instance = Spawn(710, player.position, track: true);
            instance.transform.SetParent(player, false);
            instance.transform.localPosition = Vector3.zero;
            return instance;
        }

        internal void PresentSpawnDeath(TutorialActor actor, Transform player, Action onPickup)
        {
            var source = actor.transform;
            var burst = Spawn(372, source.position, actor.Radius * 2);
            burst.transform.rotation = source.rotation;
            ProjectilePair(source.position, () => player.position, false, onPickup);
        }

        public void ProjectilePair(Vector3 source, Func<Vector3> target, bool reverse, Action onPickup = null)
        {
            foreach (int id in TutorialOniProjectile.EffectIds)
            {
                var instance = Spawn(id, source, track: true);
                var playback = instance.GetComponent<TutorialEffectPlayback>();
                if (playback.Trail != null && playback.Trail.Renderer) NativeProjectileTrailsSpawned++;
                instance.AddComponent<TutorialOniProjectile>().Initialize(target, reverse, PickUp);
            }

            // Either trail can reach a moving player first.
            void PickUp()
            {
                onPickup?.Invoke();
                onPickup = null;
            }
        }
        void OnDestroy()
        {
            ClearAll();
            foreach (var asset in assets.Values) asset.Dispose();
            assets.Clear();
        }
    }

    // OniMoveScript launches two independent trails which can overshoot the player.
    public sealed class TutorialOniProjectile : MonoBehaviour
    {
        internal static readonly int[] EffectIds = { 15, 391 };
        Func<Vector3> target;
        Action onPickup;
        bool reverse, stopped;
        Vector3 velocity;
        float speed = 1, age, stoppedTime;
        public void Initialize(Func<Vector3> destination, bool reversed, Action pickup = null)
        {
            target = destination; reverse = reversed; onPickup = pickup;
            float x = UnityEngine.Random.Range(-10f, 10f), z = UnityEngine.Random.Range(-10f, 10f);
            velocity = new Vector3(x, reverse ? 0 : UnityEngine.Random.Range(5f, 10f), z);
        }
        void Update() => Step(Time.deltaTime);

        internal void Step(float dt)
        {
            if (stopped) { stoppedTime += dt; if (stoppedTime > .5f) Destroy(gameObject); return; }
            // Bounce at the player's feet, but collect at the centre of the avatar.
            Vector3 destination = target();
            float floor = destination.y;
            if (!reverse) destination.y += .8f;
            Vector3 delta = destination - transform.position;
            float distance = delta.magnitude;
            if (distance <= dt * (speed + dt * 5) || distance < .3f)
            {
                transform.position = destination;
                stopped = true;
                onPickup?.Invoke();
                return;
            }
            if (distance > 50 || age > 5) { stopped = true; return; }
            Vector3 previous = transform.position;
            if (reverse)
            {
                velocity *= 1 - dt * 2; velocity += delta * (dt * 4);
                transform.position += velocity * dt;
            }
            // Preserve the initial flyby, then settle on the avatar even at low frame rates.
            else if (age >= 2 && distance < 1.5f)
            {
                transform.position = Vector3.MoveTowards(previous, destination, speed * dt);
            }
            else
            {
                delta.y = 0; speed += dt * 5;
                velocity.x *= 1 - dt * 2; velocity.z *= 1 - dt * 2;
                velocity += delta * (dt * 2); velocity.y -= 9.8f * dt;
                Vector3 planar = new Vector3(velocity.x, 0, velocity.z).normalized * speed;
                planar.y = velocity.y; transform.position += planar * dt;
                if (velocity.y < 0 && transform.position.y < floor)
                {
                    var point = transform.position;
                    point.y = floor;
                    transform.position = point;
                    velocity.y *= -.5f;
                }
            }
            Vector3 movement = transform.position - previous;
            if (movement.sqrMagnitude > .0000001f) transform.rotation = Quaternion.LookRotation(movement);
            age += dt;
        }
    }
}

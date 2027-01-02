using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using FFOne.UI;
using UnityEngine;
namespace FFOne.World
{
    /// <summary>Original Status buff slots and XDT effects, played through the accepted editable FX runtime.</summary>
    public sealed class NativeBuffPresentation : MonoBehaviour
    {
        const int Stun = 1 << 9, Sleep = 1 << 10;
        const int Immobilized = Stun | Sleep;

        // A stun still blocks control and owns its sound and effects. The
        // transport keeps the rider's pose and landing transitions.
        internal static bool OverridesLocomotion(int condition, bool riding) =>
            (condition & (riding ? Sleep : Immobilized)) != 0;

        readonly Dictionary<int, GameObject> loops = new();
        readonly HashSet<int> attemptedMissing = new();
        int desired, applied;
        Camera view;
        NetworkEntityView actor;
        NativeAvatarPreview avatar;
        float actorHeight;
        float effectScale = 1;
        public IReadOnlyCollection<int> MissingEffectIds => attemptedMissing;
        public IReadOnlyDictionary<int, GameObject> ActiveLoops => loops;
        public void SetCondition(int flags, Camera camera, float scale = 1)
        {
            desired = flags;
            view = camera;
            effectScale = scale;
            // The last cleared condition still needs one tick to stop its effects and restore movement.
            enabled = desired != 0 || applied != 0;
        }
        void Awake()
        {
            TryGetComponent(out actor);
            TryGetComponent(out avatar);
            if (actor && actor.Definition != null) actorHeight = actor.Definition.Height;
            else if (TryGetComponent<FFOne.Tutorial.TutorialActor>(out var tutorialActor)) actorHeight = tutorialActor.Height;
        }
        void LateUpdate()
        {
            if (desired == 0 && applied == 0) return;
            // Entity interest can precede asynchronous accepted model publication.
            if (actor && actor.Definition?.HiddenMarker != true && !(actor.Avatar && actor.Avatar.IsReady)
                && !actor.GetComponentInChildren<Renderer>()) return;
            if (avatar && !avatar.IsReady) return;
            // NPC locomotion and conditions share one animation owner.
            bool livingPlayer = !actor || !actor.IsNpc && actor.Entity.Hp > 0;
            bool riding = avatar && avatar.HasTransportPose;
            bool overridePose = OverridesLocomotion(desired, riding);
            if (livingPlayer && (desired & Immobilized) != 0)
            {
                if (avatar && avatar.PlayerAnimation && !avatar.PlayerAnimation.IsDying)
                {
                    bool sleeping = (desired & Sleep) != 0;
                    bool entering = (applied & Immobilized) == 0 || sleeping != ((applied & Sleep) != 0);
                    if (entering && !sleeping) avatar.PlayContactSound("audio/sfx/nano_skills/stun/root/stun_root_generic");
                    if (overridePose && entering)
                    {
                        avatar.PlayerAnimation.ResetLocomotion();
                        avatar.PlayerAnimation.CancelUpperMotion();
                    }
                    if (overridePose && !avatar.PlayLocomotion(sleeping ? "sleep" : "stun", entering))
                        avatar.PlayLocomotion("stand1");
                }
                else if (!avatar && actor) actor.Animate("stand1");
            }
            if (actor && livingPlayer && !overridePose && OverridesLocomotion(applied, riding))
            { actor.LastClip = null; actor.PresentPlayerMovement(); }
            var catalog = desired != 0 ? GameplayUiCatalog.Load() : null;
            for (int id = 1; id <= 25; id++)
            {
                int bit = 1 << (id - 1);
                if ((desired & bit) == 0)
                {
                    if ((applied & bit) != 0 && loops.Remove(id, out var old) && old) Destroy(old);
                    continue;
                }
                int loop = catalog.BuffEffect(id);
                if (loop > 0 && !attemptedMissing.Contains(loop) && (!loops.TryGetValue(id, out var current) || !current))
                    loops[id] = Spawn(id, loop, false, 0);
                if ((applied & bit) == 0) PlayInstant(catalog, id);
            }
            applied = desired;
            if (applied == 0) enabled = false;
        }
        internal void ReplayActiveInstant(int id)
        {
            // Status.ProcessSkillResult flashes the successful effect even if a
            // Nano already supplies it. LateUpdate owns the first activation.
            if ((applied & desired & (1 << (id - 1))) != 0)
                PlayInstant(GameplayUiCatalog.Load(), id);
        }
        void PlayInstant(GameplayUiCatalog catalog, int id)
        {
            int instant = catalog.BuffEffect(id, true);
            if (instant > 0) Spawn(id, instant, true, 0);
        }
        GameObject Spawn(int buffId, int effect, bool instant, float lifetime)
        {
            if (!EffectPrefabs.Load(EffectPrefabs.Resource(effect)))
            {
                if (attemptedMissing.Add(effect)) Debug.LogWarning("Missing buff effect prefab ES" + effect);
                return null;
            }
            Transform anchor = Anchor(buffId, instant);
            Vector3? position = null;
            if (buffId == 10)
            {
                float height = actor && actor.Hostile
                    ? actor.TargetHeight / Mathf.Max(.001f, Mathf.Abs(transform.lossyScale.y))
                    : actorHeight;
                position = StunFallback(transform, anchor, height);
                if (position.HasValue && actor && actor.Hostile)
                    position += Vector3.up * .15f;
                if (position.HasValue) anchor = transform;
            }
            try
            {
                var result = NativeCombatEffect.Spawn(anchor, effect, effectScale, false, view, lifetime, position);
                // Status and its instant coroutine apply a quarter-turn only
                // when they found a source attachment marker; root fallback is identity.
                result.transform.localRotation = anchor == transform ? Quaternion.identity : Quaternion.Euler(90, 0, 0);
                return result;
            }
            catch (Exception error)
            { attemptedMissing.Add(effect); Debug.LogError("Buff ES" + effect + ": " + error.Message); return null; }
        }
        // Status.UpdateSkillBuff uses the "state" socket. Some mob rigs
        // (including Sneaky Spawn) have none and their origin is at the feet.
        internal static Vector3? StunFallback(Transform actor, Transform socket, float height)
        {
            if (height <= 0) return null;
            if (socket && socket != actor && actor.InverseTransformPoint(socket.position).y >= height * .8f)
                return null;
            return actor.TransformPoint(Vector3.up * height);
        }
        Transform Anchor(int id, bool instant)
        {
            string name = id switch { 10 => "state", 11 when instant => "state", 12 => "state", 13 => "Bip01 Footsteps", 14 or 15 or 16 => "state", 19 => "center", _ => null };
            if (name == null) return transform;
            var nodes = GetComponentsInChildren<Transform>(true);
            var target = nodes.FirstOrDefault(t => string.Equals(t.name, name, StringComparison.OrdinalIgnoreCase));
            if (!target && id == 19)
            {
                target = nodes.FirstOrDefault(t => t.name == "Bip01 spine");
                if (!target) target = nodes.FirstOrDefault(t => t.name == "Bip01 spine1");
            }
            return target ? target : transform;
        }
        void OnDestroy() { foreach (var value in loops.Values) if (value) Destroy(value); loops.Clear(); }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FFOne.Tutorial;
using FFOne.UI;
using FFOne.World;
using UnityEngine;

namespace FFOne.Content
{
    // All actors of one XDT type share a single interval, including alternate
    // takes, localized voices and replacement actors streamed into the world.
    internal sealed class MobSoundCooldown
    {
        readonly Dictionary<int, double> next = new();

        internal bool CanPlay(int type, double now) => type <= 0 || !next.TryGetValue(type, out var time) || now >= time;

        internal bool TryPlay(int type, double now)
        {
            if (!CanPlay(type, now)) return false;
            if (type > 0) next[type] = now + 30;
            return true;
        }

        internal void Clear() => next.Clear();
    }

    [DisallowMultipleComponent, RequireComponent(typeof(Animator))]
    public sealed class NativeNpcAnimator : MonoBehaviour
    {
        public const string Layer = "Motion";
        public const string AttackLayer = "Melee";
        public const string WoundLayer = "Wound";
        const string OnceSuffix = " (Once)";
        public const string LoopSuffix = " (Loop)";
        public const string SpeedParameter = "MotionSpeed";
        static readonly int SpeedId = UnityEngine.Animator.StringToHash(SpeedParameter);
        static readonly int ImmediateId = UnityEngine.Animator.StringToHash("Immediate");
        static readonly int ReturnToReadyId = UnityEngine.Animator.StringToHash("ReturnToReady");
        static readonly int GaitId = UnityEngine.Animator.StringToHash("Gait");
        static readonly int EmptyStateId = UnityEngine.Animator.StringToHash("Empty");
        const string ReadySlot = "Motion.ready (Loop)";
        static readonly int ReadyId = UnityEngine.Animator.StringToHash(ReadySlot);

        // The order within a selector is shared with the controller's Entry transitions.
        // Keep the original slot paths because existing overrides refer to those clips.
        internal static readonly (string Group, string Selector, string[] States)[] MotionGroups =
        {
            ("Locomotion", "Gait", new[] { "walk (Loop)", "run (Loop)" }),
            ("Locomotion", "Stand", new[] { "stand1 (Loop)", "stand2 (Loop)", "stand3 (Loop)", "stand4 (Loop)",
                "stand (Loop)", "nif-default (Loop)", "idle (Loop)" }),
            ("Conditions", "Condition", new[] { "death", "die", "stun (Loop)", "sleep (Loop)", "hit", "wound", "dodge" }),
            ("Actions", "Action", new[] { "melee1", "melee2", "melee3", "attack1", "woundupper", "melee1upper", "melee2upper", "dodgeupper" }),
            ("Skills", "Skill", new[] { "skill0", "skill1", "skill2", "skill3", "corruptak", "readyspell", "megatak_readyspell",
                "corruptak_readyspell", "readyspell (Loop)", "corruptak_readyspell (Loop)", "megatak_readyspell (Loop)" }),
            ("Cinematic", "Shot", new[] { "A", "B" })
        };
        internal static readonly (string Layer, string[] States)[] OverlayGroups =
        {
            (AttackLayer, new[] { "Empty", "melee1", "melee2", "melee3", "melee1 (Loop)", "melee2 (Loop)", "melee3 (Loop)" }),
            (WoundLayer, new[] { "Empty", "wound", "wound (Loop)" })
        };
        internal static readonly IReadOnlyDictionary<string, (string Trigger, string Selector, int Value)> Requests = BuildRequests();

        static Dictionary<string, (string, string, int)> BuildRequests()
        {
            var requests = new Dictionary<string, (string, string, int)>(StringComparer.Ordinal)
            {
                ["Motion.Rest"] = ("Rest", null, 0),
                [ReadySlot] = ("Ready", null, 0)
            };
            foreach (var (group, selector, states) in MotionGroups)
            {
                int first = selector is "Gait" or "Stand" ? 1 : 0;
                for (int i = 0; i < states.Length; i++)
                    requests.Add(Layer + "." + group + "." + states[i], ("Play" + group, selector, first + i));
            }
            foreach (var (layer, states) in OverlayGroups)
                for (int i = 0; i < states.Length; i++)
                    requests.Add(layer + "." + states[i], ("Play" + layer, layer, i));
            return requests;
        }

        [SerializeField] Animator animator;
        [Tooltip("The model rests on its origin even when its skeleton has no usable foot markers.")]
        [UnityEngine.Serialization.FormerlySerializedAs("chassisSupport")]
        [SerializeField] bool rootSupport;
        internal bool RootSupport => rootSupport;
        [SerializeField] Transform groundAnchor;
        [SerializeField] float groundAnchorHeight;
        const float TrafficClearance = .08f;
        [Serializable]
        struct Wheel
        {
            public Transform Hub;
            public float Radius;
            [NonSerialized] public float SurfaceOffset;
        }
        [SerializeField] Wheel[] wheels = Array.Empty<Wheel>();
        float nextWheelProbe;
        Vector3 lastWheelProbe;
        internal bool HasGroundAnchor => groundAnchor;
        [SerializeField, Min(0)] float speechClearance;
        internal float SpeechClearance => speechClearance * transform.lossyScale.y;
        [SerializeField, Min(.1f)] float dialogueDistanceScale = 1;
        // Shared rigs may need a different shot for just one of their NPC variants.
        [SerializeField] int[] dialogueDistanceTypes = Array.Empty<int>();
        internal float DialogueDistanceScale(int npcType) =>
            dialogueDistanceTypes.Length == 0 || Array.IndexOf(dialogueDistanceTypes, npcType) >= 0 ? dialogueDistanceScale : 1;
        public TutorialAnimationSound[] AnimationSounds = Array.Empty<TutorialAnimationSound>();
        public TutorialFaceTexture[] Faces = Array.Empty<TutorialFaceTexture>();
        [SerializeField] AnimationClip[] sequenceMotions = Array.Empty<AnimationClip>();
        [SerializeField] bool sourceDeltaActions;
        readonly Dictionary<string, AnimationClip> clips = new(StringComparer.Ordinal);
        readonly Dictionary<string, string> slots = new(StringComparer.Ordinal);
        AnimationClip rest;
        AnimatorOverrideController sequence, sequenceSource;
        GeneratedRenderResources sequenceOwner;
        bool nextSlot;
        string pendingMotion;
        internal TutorialAnimationEffectReceiver TutorialEvents { get; set; }
        internal NetworkWorldController EventWorld { get; set; }
        internal NetworkEntityView EventActor { get; set; }
        int state, currentLayer, loopingActionLayer, activeAttackLayer, activeWoundLayer;
        int movementHoldLayer, movementHoldState;
        bool reachedEnd;
        AudioSource audioSource, animationVoice;
        ContentAssets.Scope soundAssets;
        CancellationTokenSource soundLifetime;
        Dictionary<int, CancellationTokenSource> effectLoads;
        readonly Dictionary<(Renderer Renderer, int Slot), Texture> replacedFaces = new();

        public Animator Animator => animator ? animator : animator = GetComponent<Animator>();
        public string CurrentClip { get; private set; }
        public AnimationClip CurrentMotion { get; private set; }
        public float MotionTime
        {
            get
            {
                var info = Animator.GetCurrentAnimatorStateInfo(currentLayer);
                if (info.fullPathHash != state && Animator.IsInTransition(currentLayer)) info = Animator.GetNextAnimatorStateInfo(currentLayer);
                if (info.fullPathHash == state && CurrentMotion) return info.normalizedTime * CurrentMotion.length;
                return CurrentMotion && (currentLayer > 0 || info.fullPathHash == ReadyId && Animator.GetBool(ReturnToReadyId))
                    ? CurrentMotion.length : 0;
            }
        }
        internal bool ReachedEnd => reachedEnd || CurrentMotion && MotionTime >= CurrentMotion.length;

        internal static string SelectStand(int roll, string previous)
        {
            if (roll < 0 || roll >= 100) throw new ArgumentOutOfRangeException(nameof(roll));
            string selected = roll < 40 ? "stand1" : roll < 70 ? "stand2" : roll < 90 ? "stand3" : "stand4";
            return selected == previous ? "stand1" : selected;
        }

        internal bool PlayWorldIdle(int roll, bool restart)
        {
            string stand = SelectStand(roll, CurrentClip);
            if (Play(stand, true, .3f, restart)) return true;
            // The override defines the resting pose even on props and rigs without stand1.
            if (!rest) return false;
            string name = MotionName(rest);
            return rest.isLooping ? Play(name[..^LoopSuffix.Length], true, .3f, restart)
                : Play(name, false, .3f, restart);
        }

        internal static string MotionName(AnimationClip clip) => clip.name.EndsWith(OnceSuffix, StringComparison.Ordinal)
            ? clip.name[..^OnceSuffix.Length] : clip.name;

        void IndexMotions()
        {
            if (clips.Count != 0 || Animator.runtimeAnimatorController is not AnimatorOverrideController controller) return;
            rest = controller["Motion.Rest"];
            var bindings = new List<KeyValuePair<AnimationClip, AnimationClip>>(controller.overridesCount);
            controller.GetOverrides(bindings);
            var cues = Application.isPlaying && (EventWorld || TutorialEvents)
                ? ContentAssets.Load<NpcAnimationCues>(NpcAnimationCues.Catalog) : null;
            foreach (var binding in bindings)
            {
                if (!binding.Value) continue;
                if (cues) cues.Bind(controller.name, binding.Value);
                if (binding.Key.name == "Motion.Rest") continue;
                string slot = binding.Key.name;
                if (slot.StartsWith("Motion.", StringComparison.Ordinal))
                {
                    string name = MotionName(binding.Value);
                    clips.Add(name, binding.Value);
                    slots.Add(name, slot);
                }
                else slots.Add(slot, slot);
            }
            foreach (var clip in sequenceMotions)
            {
                if (!clip) continue;
                if (cues) cues.Bind(controller.name, clip);
                clips.Add(MotionName(clip), clip);
            }
            if (rest)
            {
                string name = MotionName(rest);
                clips.TryAdd(name, rest);
                slots.TryAdd(name, "Motion.Rest");
            }
        }

        internal IEnumerable<AnimationClip> GetMotions()
        {
            IndexMotions();
            return clips.Values;
        }

        public AnimationClip GetClip(string name, bool loop)
        {
            if (string.IsNullOrEmpty(name)) return null;
            IndexMotions();
            return clips.GetValueOrDefault(name + (loop ? LoopSuffix : ""));
        }

        internal bool HasOverlay(string name)
        {
            IndexMotions();
            return slots.ContainsKey(ActionLayer(name) + "." + name);
        }

        string SequenceSlot(AnimationClip clip)
        {
            // Each actor owns its overrides. Keep the outgoing clip alive while
            // the Animator blends into the next shot.
            if (!sequence)
            {
                sequenceSource = (AnimatorOverrideController)Animator.runtimeAnimatorController;
                sequenceOwner = GeneratedRenderResources.For(gameObject);
                sequence = sequenceOwner.Own(Instantiate(sequenceSource));
                Animator.runtimeAnimatorController = sequence;
            }
            string slot = nextSlot ? "Motion.Cinematic.B" : "Motion.Cinematic.A";
            nextSlot = !nextSlot;
            sequence[slot] = clip;
            return slot;
        }

        void OnDestroy()
        {
            StopAnimationEvents();
            if (audioSource) Destroy(audioSource);
            if (animationVoice) Destroy(animationVoice);
            if (!sequence || !sequenceOwner) return;
            if (animator && animator.runtimeAnimatorController == sequence)
                animator.runtimeAnimatorController = sequenceSource;
            sequenceOwner.Release(sequence);
        }

        public static string ActionLayer(string name) => name is "wound" ? WoundLayer
            : name is "melee1" or "melee2" or "melee3" ? AttackLayer : null;

        internal bool ActionPlaying(string layerName)
        {
            int layer = Animator.GetLayerIndex(layerName);
            if (layer < 1 || !Animator.isInitialized || Animator.GetLayerWeight(layer) == 0) return false;
            var info = Animator.GetCurrentAnimatorStateInfo(layer);
            return !info.IsName(layerName + ".Empty") && info.normalizedTime < 1;
        }

        internal bool PlayWorldAction(string name)
        {
            string lane = ActionLayer(name);
            int layer = lane == null || !HasOverlay(name) ? -1 : Animator.GetLayerIndex(lane);
            if (layer > 0 && Animator.isInitialized && Animator.GetLayerWeight(layer) > 0)
            {
                var info = Animator.GetCurrentAnimatorStateInfo(layer);
                if (info.IsName(lane + "." + name) && info.normalizedTime < 1)
                {
                    state = info.fullPathHash;
                    currentLayer = layer;
                    CurrentClip = name;
                    CurrentMotion = GetClip(name, false);
                    reachedEnd = false;
                    UpdateMovementHold(lane);
                    return true;
                }
            }
            if (!Play(name, false, restart: true)) return false;
            // Timeline actions can hold their last frame or replay at an authored cue.
            // Only an ordinary full-body combat action can return on its own.
            if (currentLayer == 0 && GetClip("ready", true))
            {
                Animator.SetBool(ReturnToReadyId, true);
                // A queued attack from ready must already own the movement hold
                // when the network view checks it again in the same frame.
                if (BaseMotion() == ReadyId && Animator.isActiveAndEnabled) Animator.Update(0);
            }
            UpdateMovementHold(lane);
            return true;
        }

        // An attack stops the mover. A subsequent wound takes ownership of the end
        // event, but a wound on its own must not stop a walking mob.
        void UpdateMovementHold(string lane)
        {
            if (lane != AttackLayer && CurrentClip != "attack1" && movementHoldState == 0) return;
            movementHoldLayer = currentLayer;
            movementHoldState = state;
        }

        internal bool HoldsWorldMovement
        {
            get
            {
                if (movementHoldState == 0) return false;
                if (movementHoldLayer == 0)
                {
                    if (state == movementHoldState && !ReachedEnd) return true;
                }
                else if (Animator.isInitialized)
                {
                    var info = Animator.GetCurrentAnimatorStateInfo(movementHoldLayer);
                    if (info.fullPathHash == movementHoldState && info.normalizedTime < 1) return true;
                }
                movementHoldState = 0;
                return false;
            }
        }

        public bool Play(string name, bool loop, float fade = .15f, bool restart = false, float speed = 1)
        {
            var clip = GetClip(name, loop);
            if (!clip) return false;
            if (!Animator.isInitialized && Animator.isActiveAndEnabled) Animator.Update(0);
            string motion = name + (loop ? LoopSuffix : "");
            string action = sourceDeltaActions || !loop && !TutorialEvents ? ActionLayer(name) : null;
            string overlay = action + "." + motion;
            int layer = action != null && slots.ContainsKey(overlay) ? Animator.GetLayerIndex(action) : 0;
            if (layer == 0) Animator.SetFloat(SpeedId, speed);
            if (layer == 0 && name is "death" or "die" or "sleep" or "stun") ClearWorldActions();
            bool same = CurrentMotion == clip && currentLayer == layer && (layer == 0 || ActionPlaying(action));
            if (same && !restart) return true;
            string slot = layer > 0 ? overlay : slots.TryGetValue(motion, out var world) ? world : SequenceSlot(clip);
            int next = UnityEngine.Animator.StringToHash(slot);
            bool resumeBase = layer == 0 && !restart && (sourceDeltaActions && currentLayer > 0 ||
                next == ReadyId && Animator.GetBool(ReturnToReadyId)) && BaseMotion() == next;
            if (sourceDeltaActions && layer > 0 && action == AttackLayer &&
                CurrentClip is not ("walk" or "run") && GetClip("ready", true))
            {
                if (BaseMotion() != ReadyId)
                {
                    Animator.SetFloat(SpeedId, 1);
                    Request(0, ReadySlot, fade <= 0);
                }
            }
            if (loopingActionLayer > 0 && loopingActionLayer != layer) ClearAction(loopingActionLayer);
            loopingActionLayer = loop && layer > 0 ? layer : 0;
            if (layer > 0)
            {
                Animator.SetLayerWeight(layer, 1);
                if (action == AttackLayer) activeAttackLayer = layer;
                if (action == WoundLayer) activeWoundLayer = layer;
            }
            RestoreFace();
            bool immediate = layer > 0 || state == 0 || fade <= 0 || same;
            state = next;
            currentLayer = layer;
            CurrentClip = name;
            CurrentMotion = clip;
            reachedEnd = false;
            if (!resumeBase) Request(layer, slot, immediate);
            return true;
        }

        void Request(int layer, string slot, bool immediate)
        {
            // Restarting the same clip also invalidates its old cues. Other layers
            // (for example locomotion during a melee attack) keep playing.
            if (effectLoads != null && effectLoads.Remove(layer, out var previous))
            {
                previous.Cancel();
                previous.Dispose();
            }
            var request = Requests[slot];
            if (layer == 0)
            {
                if (pendingMotion != null) Animator.ResetTrigger(pendingMotion);
                pendingMotion = request.Trigger;
                Animator.SetBool(ImmediateId, immediate);
                Animator.SetBool(ReturnToReadyId, false);
                if (request.Selector == "Stand") Animator.SetInteger(GaitId, 0);
            }
            if (request.Selector != null) Animator.SetInteger(request.Selector, request.Value);
            // Within locomotion the graph changes gait directly, preserving the
            // distinct entry path for cuts, restarts and interrupted transitions.
            if (request.Selector == "Gait" && !immediate && !Animator.IsInTransition(0) &&
                Animator.GetCurrentAnimatorStateInfo(0).IsTag("Moving")) return;
            Animator.SetTrigger(request.Trigger);
            if (immediate && Animator.isActiveAndEnabled) Animator.Update(0);
        }

        int BaseMotion() => ActiveMotion(0);

        int ActiveMotion(int layer) => (Animator.IsInTransition(layer)
            ? Animator.GetNextAnimatorStateInfo(layer) : Animator.GetCurrentAnimatorStateInfo(layer)).fullPathHash;

        internal void ClearWorldActions()
        {
            movementHoldState = 0;
            if (!Animator.isInitialized) return;
            ClearAction(AttackLayer);
            ClearAction(WoundLayer);
        }

        void ClearAction(string name)
        {
            int layer = Animator.GetLayerIndex(name);
            if (layer > 0) ClearAction(layer);
        }

        void ClearAction(int layer)
        {
            Request(layer, Animator.GetLayerName(layer) + ".Empty", true);
            Animator.SetLayerWeight(layer, 0);
            if (activeAttackLayer == layer) activeAttackLayer = 0;
            if (activeWoundLayer == layer) activeWoundLayer = 0;
        }

        GroundLegPose legPose;

        internal void BindLegs(Transform root, Transform[] bones) => legPose = GroundLegPose.Bind(root, bones);

        void Update() => legPose?.Restore();
        void OnDisable()
        {
            legPose?.Restore();
            StopAnimationEvents();
        }

        void StopAnimationEvents()
        {
            if (effectLoads != null)
            {
                foreach (var load in effectLoads.Values)
                {
                    load.Cancel();
                    load.Dispose();
                }
                effectLoads.Clear();
            }
            soundLifetime?.Cancel();
            soundLifetime?.Dispose();
            soundLifetime = null;
            if (audioSource) audioSource.Stop();
            if (animationVoice) animationVoice.Stop();
            soundAssets?.Dispose();
            soundAssets = null;
        }

        void LateUpdate()
        {
            if (legPose != null && CurrentClip is "stand1" or "stand2" or "stand3" or "stand4" or "stand" or "idle" or "nif-default" or "walk" or "run" &&
                Animator.isInitialized && !Animator.IsInTransition(0))
            {
                var viewer = EventWorld && EventWorld.UseNpcFootIk ? EventWorld.Player :
                    TutorialEvents && TutorialEvents.Owner && TutorialEvents.Owner.UseNpcFootIk ? TutorialEvents.Owner.Player : null;
                if (viewer && (viewer.position - transform.position).sqrMagnitude <= 35 * 35 && legPose.HasGroundSupport)
                    legPose.Apply(true, 0, Time.deltaTime);
            }
            // Keep the road contact on the actor. Raise the entire visual rig
            // while moving, including all four independently placed wheels.
            if (groundAnchor)
            {
                if (EventActor)
                {
                    var origin = transform.position;
                    origin.y = EventActor.transform.position.y + (EventActor.NpcMoving ? TrafficClearance : 0);
                    transform.position = origin;
                }
                var point = transform.InverseTransformPoint(groundAnchor.position);
                point.y = groundAnchorHeight;
                groundAnchor.position = transform.TransformPoint(point);
                PlaceWheels();
            }
            if ((activeAttackLayer == 0 && activeWoundLayer == 0) || !Animator.isInitialized) return;
            // An Empty additive state can keep the previous motion's final offsets in
            // its pose stream. Drop its weight before the next frame is rendered.
            bool released = ReleaseEmptyLayer(ref activeAttackLayer);
            released |= ReleaseEmptyLayer(ref activeWoundLayer);
            if (released) Animator.Update(0);
        }

        void PlaceWheels()
        {
            float baseY = transform.position.y;
            float scale = transform.lossyScale.y;
            // On a slope even the first metres after a stop matter. Limit
            // reuse by distance as well as time, independent of packet rate.
            if (EventWorld && EventWorld.Stream &&
                (Time.time >= nextWheelProbe || (transform.position - lastWheelProbe).sqrMagnitude >= .2f * .2f))
            {
                nextWheelProbe = Time.time + .25f;
                lastWheelProbe = transform.position;
                SampleRoad(EventWorld.Stream);
            }
            for (int i = 0; i < wheels.Length; i++)
            {
                ref var wheel = ref wheels[i];
                if (!wheel.Hub) continue;
                var point = wheel.Hub.position;
                point.y = baseY + wheel.SurfaceOffset + wheel.Radius * scale;
                wheel.Hub.position = point;
            }
        }

        void SampleRoad(WorldStreamer stream)
        {
            // Fit the chassis to the road along its wheelbase. The rear axle
            // can still be on level ground when the front is already downhill.
            // Fit only the grade. The moving rig's clearance is not a slope.
            var origin = EventActor ? EventActor.transform.position : transform.position;
            var forward = EventActor ? EventActor.transform.forward : transform.forward;
            float cross = 0, span = 0;
            for (int i = 0; i < wheels.Length; i++)
            {
                ref var wheel = ref wheels[i];
                if (!wheel.Hub) continue;
                var point = wheel.Hub.position;
                point.y = origin.y;
                float? height = stream.StandingNpcFloor(point, 2f, vehicle: true);
                wheel.SurfaceOffset = (height ?? origin.y) - origin.y;
                if (!height.HasValue) continue;
                float distance = Vector3.Dot(point - origin, forward);
                cross += distance * wheel.SurfaceOffset;
                span += distance * distance;
            }
            if (EventActor && span > .001f)
                transform.localRotation = Quaternion.AngleAxis(-Mathf.Atan(cross / span) * Mathf.Rad2Deg, Vector3.right);
        }

        bool ReleaseEmptyLayer(ref int layer)
        {
            if (layer == 0 || Animator.GetCurrentAnimatorStateInfo(layer).shortNameHash != EmptyStateId) return false;
            Animator.SetLayerWeight(layer, 0);
            layer = 0;
            return true;
        }

        bool Owns(AnimationEvent cue) => EventLayer(cue) >= 0;

        int EventLayer(AnimationEvent cue)
        {
            if (!cue.isFiredByAnimator) return -1;
            int hash = cue.animatorStateInfo.fullPathHash;
            if (hash == state) return currentLayer;
            for (int i = 0; i < Animator.layerCount; i++)
                if (ActiveMotion(i) == hash) return i;
            return -1;
        }

        public void FFOneAnimationEnd(AnimationEvent cue)
        {
            if (!cue.isFiredByAnimator) return;
            int completed = cue.animatorStateInfo.fullPathHash;
            if (completed == state) reachedEnd = true;
            if (completed == movementHoldState) movementHoldState = 0;
        }

        // RXCOM retains this spelling from its source clip.
        public void end(AnimationEvent cue) => FFOneAnimationEnd(cue);

        public void FFOneAttachedEffect(AnimationEvent cue)
        {
            if (!isActiveAndEnabled) return;
            int layer = EventLayer(cue);
            if (layer < 0) return;
            string key = cue.stringParameter;
            if (TutorialEvents) { TutorialEvents.ApplyAttachedEffect(key); return; }
            if (!EventWorld) return;
            int separator = key.IndexOf(':');
            if (separator < 1 || !int.TryParse(key.Substring(0, separator), out int id)) return;
            string node = key.Substring(separator + 1);
            var bone = GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == node);
            if (bone) SpawnEffect(id, bone, Quaternion.Euler(90, 0, 0), layer, cue.animatorStateInfo.fullPathHash);
        }

        public void FFOneParticleEffect(AnimationEvent cue)
        {
            if (!isActiveAndEnabled) return;
            int layer = EventLayer(cue);
            if (layer < 0) return;
            if (TutorialEvents) TutorialEvents.ApplyParticleEffect(cue.stringParameter);
            else if (EventWorld && int.TryParse(cue.stringParameter, out int id))
                SpawnEffect(id, transform, Quaternion.identity, layer, cue.animatorStateInfo.fullPathHash);
        }

        CancellationToken EffectToken(int layer)
        {
            effectLoads ??= new();
            if (!effectLoads.TryGetValue(layer, out var load))
                effectLoads.Add(layer, load = new CancellationTokenSource());
            return load.Token;
        }

        async void SpawnEffect(int id, Transform anchor, Quaternion rotation, int layer, int motion)
        {
            try
            {
                var world = EventWorld;
                var token = EffectToken(layer);
                var definition = await EffectPrefabs.GetAsync(EffectPrefabs.Resource(id), token);
                if (token.IsCancellationRequested || !this || !isActiveAndEnabled || !anchor || !definition ||
                    !world || world != EventWorld || !Animator || !Animator.isActiveAndEnabled ||
                    !Animator.isInitialized || layer >= Animator.layerCount || ActiveMotion(layer) != motion) return;
                var instance = NativeCombatEffect.Spawn(anchor, definition, world.View, null);
                instance.transform.localRotation = rotation;
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { Debug.LogException(error, this); }
        }

        public void FFOneAnimationSound(AnimationEvent cue)
        {
            if (!isActiveAndEnabled || !Owns(cue)) return;
            string key = cue.stringParameter;
            bool step = IsMobFootstep(key, cue.animatorStateInfo.IsTag("Moving"));
            int type = LimitedSoundType(cue, step);
            if (TutorialEvents)
            {
                if (TutorialEvents.Owner) TutorialEvents.ApplyAnimationSound(key, type);
                return;
            }
            if (!EventWorld) return;
            foreach (var sound in AnimationSounds)
            {
                if (sound.Cue != key) continue;
                var clip = sound.SelectClip((string)EventWorld.Preferences?["voice_locale"] == "ru");
                PlaySound(clip, step, type);
                break;
            }
        }

        public async void FFOneNpcSound(AnimationEvent cue)
        {
            if (!isActiveAndEnabled || !Owns(cue) || (TutorialEvents ? !TutorialEvents.Owner : !EventWorld)) return;
            var listener = TutorialEvents ? TutorialEvents.Owner.Player : EventWorld.Player;
            if (listener && (listener.position - transform.position).sqrMagnitude >= 40 * 40) return;
            bool moving = cue.animatorStateInfo.IsTag("Moving");
            string address = cue.stringParameter;
            if (address.Contains('|'))
            {
                var variants = address.Split('|');
                address = variants[UnityEngine.Random.Range(0, variants.Length)];
            }
            bool step = IsMobFootstep(address, moving);
            int type = LimitedSoundType(cue, step);
            var sounds = TutorialEvents ? TutorialEvents.Owner.MobSounds : EventWorld.MobSounds;
            if (!sounds.CanPlay(type, Time.unscaledTimeAsDouble)) return;
            try
            {
                if (address.StartsWith("audio/voice/en/", StringComparison.Ordinal) &&
                    (TutorialEvents ? TutorialEvents.Owner.VoiceRussian : (string)EventWorld.Preferences?["voice_locale"] == "ru"))
                {
                    string russian = address.Replace("/en/", "/ru/");
                    if (ContentAssets.Known(russian)) address = russian;
                }
                // Tutorial one-shots play on the world root and can outlive this actor.
                var token = (soundLifetime ??= new CancellationTokenSource()).Token;
                var assets = TutorialEvents ? ContentAssets.Gameplay : (soundAssets ??= new ContentAssets.Scope());
                var clip = await assets.GetAsync<AudioClip>(address, token);
                if (token.IsCancellationRequested || !this || !isActiveAndEnabled || !clip ||
                    (TutorialEvents ? !TutorialEvents.Owner : !EventWorld)) return;
                // Another actor may have won the interval while this clip was loading.
                if (listener && address.StartsWith("audio/voice/", StringComparison.Ordinal) &&
                    (EventWorld || TutorialEvents && TutorialEvents.Owner && !TutorialEvents.Owner.IsCinematic))
                    PlayVoice(clip, listener, type, sounds);
                else if (TutorialEvents) TutorialEvents.PlayAnimationSound(clip, type);
                else PlaySound(clip, step, type);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { Debug.LogException(error, this); }
        }

        int LimitedSoundType(AnimationEvent cue, bool step)
        {
            if (step) return 0;
            int type = 0;
            if (TutorialEvents && TutorialEvents.Definition is { Hostile: true } actor) type = actor.NpcType;
            else if (EventActor && EventActor.Hostile) type = EventActor.Entity?.NpcType ?? 0;
            if (type == 0) return 0;
            // An attack overlay and locomotion can emit events in the same frame.
            // The firing clip owns the event even when CurrentClip has changed.
            var motion = cue.animatorClipInfo.clip;
            return IsMobAttack(motion ? motion.name : CurrentClip) ? 0 : type;
        }

        internal static bool IsMobAttack(string motion) => !string.IsNullOrEmpty(motion) &&
            (motion.Contains("melee") || motion.Contains("attack") ||
            motion.StartsWith("range", StringComparison.Ordinal) || motion.StartsWith("skill", StringComparison.Ordinal) ||
            motion.StartsWith("corruptak", StringComparison.Ordinal) || motion.StartsWith("megatak", StringComparison.Ordinal) ||
            motion.StartsWith("readyspell", StringComparison.Ordinal));

        // Some combat events reuse walk samples, and some gaits also play voices.
        internal static bool IsMobFootstep(string cue, bool moving)
        {
            if (!moving) return false;
            if (cue.StartsWith("audio/", StringComparison.Ordinal))
                return (cue.StartsWith("audio/sfx/creatures/", StringComparison.Ordinal) ||
                    cue.StartsWith("audio/sfx/characters/", StringComparison.Ordinal)) &&
                    (cue.Contains("/walk") || cue.Contains("/run"));
            // Embedded events retain the original WAV cue instead of a catalog address.
            return cue.Contains("_Walk") || cue.Contains("_Run");
        }

        internal const float MobSoundGain = .7f;

        internal static float SoundGain(bool hostile, float stepGain)
        {
            // Nearby walkers already share one sound. Do not attenuate their steps twice.
            return hostile && stepGain == 1 ? MobSoundGain : stepGain;
        }

        void PlayVoice(AudioClip clip, Transform listener, int type, MobSoundCooldown sounds)
        {
            // Animation cues can include voices and footsteps on the same actor.
            // Preserve the linear 2..40 m attenuation without repanning the voice.
            float gain = Mathf.InverseLerp(40, 2, Vector3.Distance(listener.position, transform.position));
            bool hostile = EventWorld ? EventActor && EventActor.Hostile : TutorialEvents.Definition.Hostile;
            gain *= SoundGain(hostile, 1) * (EventWorld
                ? FrontendController.AudioGain(EventWorld.Preferences, "voice") : TutorialEvents.Owner.AnimationVoiceGain);
            if (gain <= 0 || !sounds.TryPlay(type, Time.unscaledTimeAsDouble)) return;
            if (!animationVoice) animationVoice = GameAudio.AddCenteredSource(gameObject, AudioBus.Voice);
            animationVoice.PlayOneShot(clip, gain);
        }

        void PlaySound(AudioClip clip, bool footstep, int type)
        {
            var world = EventWorld;
            if (!clip || !world) return;
            float volume = FrontendController.AudioGain(world.Preferences, "effects");
            if (volume <= 0 || world.Player && (world.Player.position - transform.position).sqrMagnitude >= 40 * 40 ||
                !world.MobSounds.TryPlay(type, Time.unscaledTimeAsDouble)) return;
            if (!audioSource) audioSource = GameAudio.AddSource(gameObject);
            float offset = world.View && world.Player ? Vector3.Distance(world.Player.position, world.View.transform.position) : 0;
            TutorialAnimationSound.ConfigureSpatialAudio(audioSource, 40, offset);
            audioSource.volume = volume;
            float gain = footstep && world.Replicas ? world.Replicas.MobFootstepGain(EventActor) : 1;
            audioSource.PlayOneShot(clip, SoundGain(EventActor && EventActor.Hostile, gain));
        }

        public void FFOneFaceOn(AnimationEvent cue)
        {
            if (!Owns(cue)) return;
            var faces = TutorialEvents ? TutorialEvents.Definition.Faces : Faces;
            var texture = Array.Find(faces, face => face.Name == cue.stringParameter)?.Texture;
            if (!texture) return;
            var block = new MaterialPropertyBlock();
            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
            {
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    var material = materials[i];
                    if (!material || !material.name.Contains("face") || !material.name.Contains("sub")) continue;
                    WorldNpcSkins.GetSurfaceProperties(renderer, i, block);
                    var previous = block.GetTexture("_MainTex");
                    replacedFaces.TryAdd((renderer, i), previous ? previous : material.mainTexture);
                    block.SetTexture("_MainTex", texture);
                    renderer.SetPropertyBlock(block, i);
                }
            }
        }

        public void FFOneFaceOff(AnimationEvent cue)
        {
            if (Owns(cue)) RestoreFace();
        }

        void RestoreFace()
        {
            if (replacedFaces.Count == 0) return;
            var block = new MaterialPropertyBlock();
            foreach (var (slot, texture) in replacedFaces)
            {
                if (!slot.Renderer || !texture) continue;
                slot.Renderer.GetPropertyBlock(block, slot.Slot);
                block.SetTexture("_MainTex", texture);
                slot.Renderer.SetPropertyBlock(block, slot.Slot);
            }
            replacedFaces.Clear();
        }
    }
}

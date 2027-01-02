using System;
using System.Collections.Generic;
using UnityEngine;

namespace FFOne.Content
{
    [RequireComponent(typeof(Animator))]
    public sealed class NativePlayerAnimator : MonoBehaviour
    {
        internal const string MotionSuffix = " (Player)";
        internal static string MotionName(AnimationClip clip) => clip.name.EndsWith(MotionSuffix, StringComparison.Ordinal)
            ? clip.name[..^MotionSuffix.Length] : clip.name;

        public const string BaseLayer = "Base Motion";
        public const string UpperLayer = "Upper Body";
        internal const string WalkingShotLayer = "Walking Shot";
        internal const string CombatWalkLayer = "Combat Walk";
        static readonly int WalkDirection = Animator.StringToHash("WalkDirection");
        int combatWalkLayer = -1, walkingShotLayer = -1;
        public const string DamageLayer = "Damage";
        public const string DamageClip = "woundupper";
        internal const string WeaponChangeClip = "sheath";
        internal static bool IsUpperMotion(string clip) =>
            clip == WeaponChangeClip || clip.EndsWith("upper", StringComparison.Ordinal);
        int damageLayer;
        public const string LeftTurnLayer = "Left Turn";
        public const string RightTurnLayer = "Right Turn";
        readonly Dictionary<string, int> ids = new(StringComparer.Ordinal);
        readonly Dictionary<string, AnimationClip> clips = new(StringComparer.Ordinal);
        Animator animator;
        readonly int[] pendingStates = new int[2];
        readonly int[] pendingFrames = { -1, -1 };
        public Animator Animator => animator;
        public event Action<string> SourceSound;
        internal Action<string> VoiceCue;
        readonly HashSet<int> standingStates = new();
        readonly Dictionary<int, string> soundClips = new();
        int soundState;
        float soundSeconds = -1;
        bool? swimmingLast;
        int slopeStepFrame = -1;
        bool female;
        NativeAvatarPreview avatar;
        Transform bladeTip, bladeBase;
        NativeSwordTrail swordTrail;
        int attackState;
        float attackLength, attackSoundAt;
        bool rangedAttack;
        Action attackSound;
        float leftTurn, rightTurn;
        // The controller has a separate movement graph for each set of authored poses.
        internal static readonly string[] Stances = { "", "rifle", "stick", "pistol", "bomb", "rocket", "board_", "scooter_" };
        // cnAvatarAnimation.Update selects the scooter turn pair only for vehicle types 2 and 3.
        internal static readonly string[] TurnStances = { "rifle", "scooter_" };
        internal static int Swimming => Stances.Length;
        internal static string GroundTag(int stance) => stance == 0 ? "Unarmed" : Stances[stance];
        static readonly int Height = Animator.StringToHash("Height");
        internal static readonly int BodyShape = Animator.StringToHash("BodyShape");
        internal static readonly int LeftTurn = Animator.StringToHash("LeftTurn");
        static readonly int RightTurn = Animator.StringToHash("RightTurn");
        static readonly int Locomotion = Animator.StringToHash("Locomotion");
        static readonly int Stance = Animator.StringToHash("Stance");
        static readonly int Moving = Animator.StringToHash("Moving");
        static readonly int Forward = Animator.StringToHash("Forward");
        static readonly int Side = Animator.StringToHash("Side");
        static readonly int Ready = Animator.StringToHash("Ready");
        static readonly int Airborne = Animator.StringToHash("Airborne");
        static readonly int Motion = Animator.StringToHash("Motion");
        static readonly int UpperMotion = Animator.StringToHash("UpperMotion");
        static readonly int PlayMotion = Animator.StringToHash("PlayMotion");
        static readonly int PlayUpperMotion = Animator.StringToHash("PlayUpperMotion");
        static readonly int RestartMotion = Animator.StringToHash("RestartMotion");
        static readonly int RestartUpperMotion = Animator.StringToHash("RestartUpperMotion");
        static readonly int TakeDamage = Animator.StringToHash("TakeDamage");
        static readonly int ClearDamage = Animator.StringToHash("ClearDamage");

        public void Configure(string gender, int height, int body)
        {
            Configure(ContentAssets.Load<NativePlayerAnimationProfile>(ProfileAddress(gender)), height, body);
            female = gender == "female";
        }

        internal static string ProfileAddress(string gender) => "characters/player/shared/animation/" + gender + "-profile";

        internal void Configure(NativePlayerAnimationProfile profile, int height, int body)
        {
            if (!profile || !profile.Controller || !profile.Avatar)
                throw new InvalidOperationException("Missing player animation profile, Animator Controller or Avatar. Check the published player profile references.");
            animator = GetComponent<Animator>();
            rangedAttack = false;
            animator.runtimeAnimatorController = profile.Controller;
            animator.avatar = profile.Avatar;
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.keepAnimatorStateOnDisable = true;
            ids.Clear(); clips.Clear(); soundClips.Clear(); standingStates.Clear();
            for (int i = 0; i < profile.ClipNames.Length; i++) ids.Add(profile.ClipNames[i], i);
            foreach (var clip in profile.Controller.animationClips)
            {
                string name = MotionName(clip);
                clips[name] = clip;
                if (name.EndsWith("stand1", StringComparison.Ordinal))
                    standingStates.Add(Animator.StringToHash(name));
                if (name is "die" or "stun" or "slide" or "ropedown" or "luncher" ||
                    name.StartsWith("swim", StringComparison.Ordinal) || name.EndsWith("jumpstart", StringComparison.Ordinal) ||
                    name.EndsWith("jumpend", StringComparison.Ordinal) || NativeVehicleAnimation.Sound(name) != null)
                    soundClips[Animator.StringToHash(name)] = name;
            }
            animator.Rebind();
            damageLayer = animator.GetLayerIndex(DamageLayer);
            walkingShotLayer = animator.GetLayerIndex(WalkingShotLayer);
            combatWalkLayer = animator.GetLayerIndex(CombatWalkLayer);
            SetBodyShape(height, body);
            animator.Update(0);
            animator.SetLayerWeight(1, 0);
            Array.Clear(pendingStates, 0, pendingStates.Length);
            Array.Fill(pendingFrames, -1);
            soundState = 0; soundSeconds = -1;
            leftTurn = rightTurn = 0;
        }

        public void SetBodyShape(int height, int body)
        {
            animator.SetFloat(Height, 1 - Mathf.Clamp(height, 0, 4) / 4f);
            animator.SetFloat(BodyShape, Mathf.Clamp(body, 0, 2) / 2f);
        }

        public bool Supports(string clip) => ids.ContainsKey(clip);
        internal int StandingState => animator && !animator.IsInTransition(0) &&
            standingStates.Contains(animator.GetCurrentAnimatorStateInfo(0).shortNameHash)
            ? animator.GetCurrentAnimatorStateInfo(0).shortNameHash : 0;
        internal bool IsDying => BaseIs("die") || BaseIs("death");
        internal bool CanPlantFeet(bool standing, bool moving, bool requireSlope = true)
        {
            if (!animator || animator.IsInTransition(0)) return false;
            // A dash or a suspended motor can skip UpdateLocomotion while the walk clip keeps playing.
            if (requireSlope && slopeStepFrame != Time.frameCount) moving = false;
            if (!animator.GetBool(Locomotion))
                return standing && StandingState != 0 || moving && BaseIs("walk");
            if (animator.GetBool(Airborne) || animator.GetInteger(Stance) >= 6) return false;
            return animator.GetBool(Moving) ? moving : standing;
        }
        public float Duration(string clip) => clips.TryGetValue(clip, out var value) ? value.length : 0;
        public static bool IsDirectionalPose(string clip) => clip.EndsWith("turnleft", StringComparison.Ordinal)
            || clip.EndsWith("turnright", StringComparison.Ordinal);

        static int TurnStance(string clip)
        {
            foreach (string prefix in TurnStances)
                if (clip.StartsWith(prefix, StringComparison.Ordinal)) return Array.IndexOf(Stances, prefix);
            return 0;
        }

        public void SetMovementDirection(float side, float forward, float delta)
        {
            // cnAvatarAnimation.UpdateTurn samples additive poses at 0, .5 or 1.
            // Backward diagonals reverse the turn while retaining runback.
            float amount = side == 0 ? 0 : forward == 0 ? 1 : .5f;
            bool left = forward < 0 ? side > 0 : side < 0;
            leftTurn = Mathf.MoveTowards(leftTurn, left ? amount : 0, Mathf.Max(0, delta) * 2);
            rightTurn = Mathf.MoveTowards(rightTurn, left ? 0 : amount, Mathf.Max(0, delta) * 2);
            animator.SetFloat(LeftTurn, leftTurn);
            animator.SetFloat(RightTurn, rightTurn);
        }

        public void UpdateLocomotion(float side, float forward, bool grounded, bool launched, bool armed, float delta)
            => UpdateLocomotion(side, forward, grounded, launched, armed ? "rifle" : "", false, delta);

        public void UpdateLocomotion(float side, float forward, bool grounded, bool launched, string prefix, bool ready,
            float delta, float vertical = float.NegativeInfinity, bool inWater = false, bool walking = false,
            bool slopeAdjusted = false)
        {
            // A shallow edge only becomes a fall after the motor passes half gravity.
            bool airborne = launched || !grounded && (animator.GetBool(Airborne) || vertical < -NativePlayerMotor.Gravity * .5f);
            bool swimming = inWater && grounded && !launched;
            if (swimmingLast.HasValue && swimmingLast.Value != swimming)
                VoiceCue?.Invoke(swimming ? "waterEnter" : "waterExit");
            swimmingLast = swimming;
            var (x, z) = World.WorldCoordinates.PoseAxes(side, forward);
            bool step = walking && grounded && !launched && !swimming && (x != 0 || z != 0);
            slopeStepFrame = step && slopeAdjusted ? Time.frameCount : -1;
            if (step && !ready && Play("walk"))
            {
                // The turn poses counter-rotate the spine and head over the stride.
                // Neither rig has a backward walk to pair with a reversed turn.
                SetMovementDirection(z < 0 ? 0 : x, z, delta);
                return;
            }
            // Walking Shot is synchronized with Upper Body. Combat Walk runs
            // after it so the legs keep their phase throughout the recoil.
            if (combatWalkLayer >= 0)
            {
                if (step && ready) animator.SetFloat(WalkDirection, z < 0 ? -1 : 1);
                float weight = Mathf.MoveTowards(animator.GetLayerWeight(combatWalkLayer), step && ready ? 1 : 0,
                    Mathf.Max(0, delta) * 10);
                SetCombatWalkWeight(airborne || swimming ? 0 : weight);
            }
            int stance = swimming ? Swimming : Math.Max(0, Array.IndexOf(Stances, prefix));
            bool enter = animator.GetInteger(Stance) != stance;
            if (!animator.GetBool(Locomotion))
            {
                // The spawn pose or a weapon draw may already be in the right graph.
                // Hand control to its local transitions without rewinding the playing clip.
                animator.ResetTrigger(PlayMotion);
                pendingFrames[0] = -1;
                var current = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
                enter = swimming || !current.IsTag(GroundTag(stance));
            }
            if (swimming)
            {
                // Forward takes precedence over strafing on a diagonal.
                if (z != 0) x = 0;
                enter |= animator.GetInteger(Forward) != z || animator.GetInteger(Side) != x;
            }
            animator.SetBool(Locomotion, true);
            animator.SetInteger(Stance, stance);
            animator.SetInteger(Side, x);
            animator.SetInteger(Forward, z);
            animator.SetBool(Moving, x != 0 || z != 0);
            animator.SetBool(Ready, ready);
            animator.SetBool(Airborne, airborne);
            if (enter || launched)
            {
                pendingFrames[0] = -1;
                animator.SetTrigger(PlayMotion);
            }
            if (swimming || airborne) SetMovementDirection(0, 0, 1);
            else SetMovementDirection(x, z, delta);
        }

        void SetCombatWalkWeight(float weight)
        {
            if (combatWalkLayer < 0) return;
            animator.SetLayerWeight(combatWalkLayer, weight);
            if (walkingShotLayer >= 0)
                animator.SetLayerWeight(walkingShotLayer, rangedAttack ? weight * animator.GetLayerWeight(1) : 0);
        }

        void SetUpperWeight(float weight)
        {
            animator.SetLayerWeight(1, weight);
            if (walkingShotLayer >= 0 && combatWalkLayer >= 0)
                animator.SetLayerWeight(walkingShotLayer, rangedAttack ? weight * animator.GetLayerWeight(combatWalkLayer) : 0);
        }

        internal void ResetLocomotion()
        {
            slopeStepFrame = -1;
            SetCombatWalkWeight(0);
            swimmingLast = null;
            if (animator.GetBool(Locomotion)) animator.ResetTrigger(PlayMotion);
            animator.SetBool(Locomotion, false);
            animator.SetBool(Airborne, false);
            SetMovementDirection(0, 0, 1);
        }

        internal void CancelUpperMotion()
        {
            EndWeaponAttack();
            if (!animator || animator.layerCount < 2) return;
            if (damageLayer >= 0)
            {
                animator.ResetTrigger(TakeDamage);
                animator.SetTrigger(ClearDamage);
            }
            pendingFrames[1] = -1;
            animator.ResetTrigger(PlayUpperMotion);
            animator.SetInteger(UpperMotion, -1);
            animator.SetTrigger(RestartUpperMotion);
            animator.Update(0);
            rangedAttack = false;
            SetUpperWeight(0);
            if (damageLayer >= 0) animator.SetLayerWeight(damageLayer, 0);
        }

        bool BaseIs(string clip)
        {
            int hash = UnityEngine.Animator.StringToHash(clip);
            return pendingFrames[0] == Time.frameCount ? pendingStates[0] == hash : StateIs(0, hash);
        }

        bool StateIs(int layer, int hash) => hash == (animator.IsInTransition(layer)
            ? animator.GetNextAnimatorStateInfo(layer).shortNameHash : animator.GetCurrentAnimatorStateInfo(layer).shortNameHash);

        internal void LoopDance(string clip)
        {
            // The imported clips are one-shots. Blend the final pose into the
            // opening frames independently of when the server confirms the repeat.
            int hash = Animator.StringToHash(clip);
            var state = animator.GetCurrentAnimatorStateInfo(0);
            if (animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).shortNameHash == hash) return;
            if (state.shortNameHash != hash)
            {
                // A long frame can skip the entire blend window and the return to idle.
                if (state.shortNameHash == Animator.StringToHash("stand1")) Play(clip);
                return;
            }
            const float blend = .1f;
            if ((1 - state.normalizedTime) * state.length <= blend)
                animator.CrossFadeInFixedTime(state.fullPathHash, blend, 0, 0);
        }

        public bool Play(string clip, bool restart = false)
        {
            if (!ids.TryGetValue(clip, out int id) || clip is "height" or "height_Add" or "shape" or "shape_Add" || IsDirectionalPose(clip)) return false;
            if (clip == DamageClip)
            {
                if (damageLayer < 0) return false;
                if (!animator.GetCurrentAnimatorStateInfo(damageLayer).IsName(DamageLayer + "." + DamageClip))
                {
                    animator.SetLayerWeight(damageLayer, 1);
                    animator.SetTrigger(TakeDamage);
                }
                return true;
            }
            int layer = IsUpperMotion(clip) ? 1 : 0;
            int hash = UnityEngine.Animator.StringToHash(clip);
            if ((layer == 1 && (restart || attackState != hash)) || clip is "death" or "die" or "stun")
                EndWeaponAttack();
            if (layer == 1)
                rangedAttack = clip is "rifleattack1upper" or "pistolattack1upper" or "rocketattack1upper" or "bombattack1upper";
            else
            {
                SetCombatWalkWeight(0);
                animator.SetBool(Locomotion, false);
                animator.SetBool(Airborne, false);
                animator.SetInteger(Stance, TurnStance(clip));
                if (clip != "walk" && !clip.EndsWith("run", StringComparison.Ordinal) && !clip.EndsWith("runback", StringComparison.Ordinal)
                    && !clip.EndsWith("stand1", StringComparison.Ordinal) && !clip.EndsWith("ready", StringComparison.Ordinal))
                    SetMovementDirection(0, 0, 1);
            }
            int trigger = layer == 0 ? PlayMotion : PlayUpperMotion;
            int motion = layer == 0 ? Motion : UpperMotion;
            if (restart)
            {
                // AvatarAttack enters the running shot with a 0.15 s crossfade.
                // A burst must retrigger immediately, even during that first fade.
                bool blendEntry = layer == 1 && rangedAttack && animator.GetBool(Locomotion) &&
                    animator.GetBool(Moving) && !animator.GetBool(Airborne) &&
                    (combatWalkLayer < 0 || animator.GetLayerWeight(combatWalkLayer) == 0) &&
                    !animator.IsInTransition(1) && animator.GetCurrentAnimatorStateInfo(1).IsName(UpperLayer + ".Empty");
                if (layer == 1 && !blendEntry) SetUpperWeight(1);
                animator.ResetTrigger(trigger);
                animator.SetInteger(motion, id);
                int restartTrigger = layer == 0 ? RestartMotion : RestartUpperMotion;
                animator.SetTrigger(blendEntry ? trigger : restartTrigger);
                animator.Update(0);
                pendingFrames[layer] = -1;
                if (layer == 1 && clip.EndsWith("attack1upper", StringComparison.Ordinal))
                {
                    attackState = hash;
                    attackLength = Duration(clip);
                    attackSoundAt = WeaponSoundTime(clip, female);
                    if (bladeTip && bladeBase && clip == "stickattack1upper") swordTrail.Start(bladeTip, bladeBase);
                }
                return true;
            }
            if (pendingFrames[layer] == Time.frameCount && pendingStates[layer] == hash) return true;
            if (StateIs(layer, hash))
            {
                // Reaffirming the active pose cancels a different request that
                // shared this layer but has not been evaluated yet.
                animator.ResetTrigger(trigger);
                pendingFrames[layer] = -1;
                return true;
            }
            animator.SetInteger(motion, id);
            animator.SetTrigger(trigger);
            pendingStates[layer] = hash;
            pendingFrames[layer] = Time.frameCount;
            return true;
        }

        void LateUpdate()
        {
            if (!animator || animator.layerCount < 2) return;
            TickMotionSound();
            TickWeaponAttack();
            if (damageLayer >= 0)
            {
                float weight = animator.GetCurrentAnimatorStateInfo(damageLayer).IsName(DamageLayer + ".Empty") ? 0 : 1;
                if (animator.IsInTransition(damageLayer))
                    weight = 1 - Mathf.Clamp01(animator.GetAnimatorTransitionInfo(damageLayer).normalizedTime);
                animator.SetLayerWeight(damageLayer, weight);
            }
            for (int layer = 0; layer < pendingFrames.Length; layer++)
                if (pendingFrames[layer] >= 0 && StateIs(layer, pendingStates[layer])) pendingFrames[layer] = -1;
            int emptyHash = UnityEngine.Animator.StringToHash(UpperLayer + ".Empty");
            bool empty = animator.GetCurrentAnimatorStateInfo(1).fullPathHash == emptyHash;
            if (animator.IsInTransition(1))
            {
                bool enteringEmpty = animator.GetNextAnimatorStateInfo(1).fullPathHash == emptyHash;
                float progress = Mathf.Clamp01(animator.GetAnimatorTransitionInfo(1).normalizedTime);
                SetUpperWeight(enteringEmpty ? 1 - progress : empty ? progress : 1);
            }
            else if (!empty) SetUpperWeight(1);
            else if (pendingFrames[1] != Time.frameCount) SetUpperWeight(0);
        }
        internal void BindWeaponTrail(NativeAvatarPreview owner, int weaponType)
        {
            avatar = owner;
            swordTrail?.Stop();
            bladeTip = weaponType is 1 or 2 ? owner.FindWeaponLink("Stag01") : null;
            bladeBase = bladeTip ? owner.FindWeaponLink("Stag02") : null;
            if (!bladeTip || !bladeBase)
            {
                swordTrail?.Dispose();
                swordTrail = null;
                return;
            }
            swordTrail ??= new NativeSwordTrail(transform);
            if (attackState == Animator.StringToHash("stickattack1upper"))
                swordTrail.Start(bladeTip, bladeBase);
        }

        // Called after the final socket scale correction in NativeAvatarPreview.
        internal void SampleWeaponTrail()
        {
            if (attackState != 0 && bladeTip && bladeBase) swordTrail?.Sample();
        }

        // CharacterSelection's attack event differs on the two stick and rocket clips.
        internal static float WeaponSoundTime(string clip, bool female) => clip switch
        {
            "stickattack1upper" => female ? .392f : .296f,
            "rocketattack1upper" when female => .293333f,
            _ => .25f
        };

        internal void QueueWeaponSound(Action cue)
        {
            // A FIRE receipt can arrive after the upper-body clip finished.
            if (attackState == 0) cue();
            else attackSound = cue;
        }

        internal void TickWeaponAttack()
        {
            if (attackState == 0) return;
            if (avatar && avatar.PersonalVehicleId != 0)
            {
                EndWeaponAttack();
                return;
            }
            var state = animator.GetCurrentAnimatorStateInfo(1);
            if (animator.IsInTransition(1) && animator.GetNextAnimatorStateInfo(1).shortNameHash == attackState)
                state = animator.GetNextAnimatorStateInfo(1);
            if (state.shortNameHash != attackState)
            {
                EndWeaponAttack();
                return;
            }
            float seconds = state.normalizedTime * attackLength;
            if (attackSound != null && seconds >= attackSoundAt)
            {
                var cue = attackSound;
                attackSound = null;
                cue();
            }
            if (seconds >= .75f || state.normalizedTime >= 1) EndWeaponAttack();
        }

        void EndWeaponAttack()
        {
            attackState = 0;
            attackSound = null;
            swordTrail?.Stop();
        }

        void OnDisable()
        {
            slopeStepFrame = -1;
            EndWeaponAttack();
        }
        void OnDestroy() => swordTrail?.Dispose();

        internal void TickMotionSound()
        {
            if (SourceSound == null && VoiceCue == null) return;
            var state = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
            if (!soundClips.TryGetValue(state.shortNameHash, out string name)) { soundState = 0; soundSeconds = -1; return; }
            float length = Duration(name);
            float seconds = state.normalizedTime * length;
            if (soundState != state.fullPathHash || seconds < soundSeconds) soundSeconds = -1;
            // Retrobution's sound event belongs to the clip. A cancelled state
            // must not produce a delayed voice over the next pose.
            string vehicle = NativeVehicleAnimation.Sound(name);
            float at = vehicle != null ? NativeVehicleAnimation.SoundSeconds : .25f;
            // Looping motions repeat their event on each cycle. An update
            // spanning several loops should only play the most recent occurrence.
            if (state.loop && length > 0 && seconds >= at)
                at += Mathf.Floor((seconds - at) / length) * length;
            if (soundSeconds < at && seconds >= at)
            {
                string effect = name switch
                {
                    "ropedown" => "SFX_Zipline_Final.wav",
                    "luncher" => "Avatar_Flying.wav",
                    _ => vehicle
                };
                if (effect != null) SourceSound?.Invoke(effect);
                else VoiceCue?.Invoke(name);
            }
            soundState = state.fullPathHash; soundSeconds = seconds;
        }
    }
}

using System;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using UnityEngine;

namespace FFOne.Tutorial
{
    // Animation lives on the model child; the controller/effect owner lives
    // outside it. Preserve the original tag_p time and bone name in the clip.
    [RequireComponent(typeof(NativeNpcAnimator))]
    public sealed class TutorialAnimationEffectReceiver : MonoBehaviour
    {
        public TutorialCinematicEffects Effects;
        public TutorialController Owner;
        public TutorialActorDefinition Definition;
        internal enum Completion { Loop, Replay, Hold, Ready, Despawn }
        TutorialActor dying;
        int idleCycles;
        bool deathEffectPlayed;
        float deathDeadline;
        // The last defeated actor must not block the next encounter if its
        // Animator stops evaluating or never delivers the end of the state.
        internal bool FinishingDeath => dying && Time.time < deathDeadline;
        NativeNpcAnimator animation;
        bool paused;
        Completion completion;
        internal bool Attacking => completion == Completion.Ready && animation.CurrentClip is "melee1" or "melee2" && !animation.ReachedEnd;

        internal static void PlayMeleeAttack(TutorialActor actor)
        {
            string clip = UnityEngine.Random.Range(0, 2) == 0 ? "melee1" : "melee2";
            foreach (var receiver in actor.Animations)
                if (receiver.PlayNpc(clip, Completion.Ready, .15f) ||
                    clip == "melee2" && receiver.PlayNpc("melee1", Completion.Ready, .15f)) return;
        }

        internal bool PlayNpc(string clip, Completion after, float fade = .3f,
            TutorialNpcPose pose = TutorialNpcPose.Forced)
        {
            float speed = clip == "walk" ? Definition?.WalkAnimationSpeed ?? 1
                : clip == "run" ? Definition?.RunAnimationSpeed ?? 1
                // The bridge wide shot lasts 1.5s. Reach the main descent before the cut.
                : clip == "fall" && Definition?.NpcType == 2968 ? 2.5f : 1;
            bool changed = animation.CurrentClip != clip;
            if (!animation.Play(clip, after == Completion.Loop, fade, after != Completion.Loop, speed)) return false;
            if (paused) animation.Animator.speed = 1;
            paused = false;
            completion = after;
            var actor = GetComponentInParent<TutorialActor>();
            if (actor) actor.AnimationPose = pose;
            if (changed)
            {
                idleCycles = 0;
                if (actor && actor.Hostile && pose == TutorialNpcPose.Rest && clip == "stand4" && Effects)
                    NativeCombatEffect.PresentIdleSplash(Effects.transform, actor.transform, actor.Radius, actor.Height, Owner.ViewCamera);
            }
            dying = after == Completion.Despawn ? actor : null;
            if (dying) deathDeadline = Time.time + fade + animation.CurrentMotion.length / speed;
            deathEffectPlayed = false;
            return true;
        }

        internal void PauseNpc()
        {
            paused = true;
            animation.Animator.speed = 0;
        }

        internal void LateUpdate()
        {
            // Re-evaluate ambient stands at each loop boundary. Forced Timeline poses
            // and the combat ready loop must never start another idle or fire its cue.
            if (completion == Completion.Loop && !paused && animation.CurrentMotion &&
                animation.CurrentClip is "stand1" or "stand2" or "stand3" or "stand4")
            {
                int cycles = Mathf.FloorToInt(animation.MotionTime / animation.CurrentMotion.length);
                if (cycles <= idleCycles) return;
                idleCycles = cycles;
                var actor = GetComponentInParent<TutorialActor>();
                if (!actor || !actor.Hostile || actor.AnimationPose != TutorialNpcPose.Rest) return;
                string stand = NativeNpcAnimator.SelectStand(UnityEngine.Random.Range(0, 100), animation.CurrentClip);
                if (!PlayNpc(stand, Completion.Loop, .3f, TutorialNpcPose.Rest))
                    PlayNpc("stand1", Completion.Loop, .3f, TutorialNpcPose.Rest);
                return;
            }
            // DeadMotion runs only for a kill. Scripted deaths have their own Timeline cues.
            if (dying)
            {
                bool finished = !FinishingDeath || animation.ReachedEnd;
                if (!deathEffectPlayed && (finished || animation.CurrentMotion && animation.MotionTime >= animation.CurrentMotion.length - 1))
                {
                    deathEffectPlayed = true;
                    Owner.PresentSpawnDeath(dying);
                }
                if (finished && Owner.Actor(dying.RuntimeId) == dying.gameObject) Owner.RemoveActor(dying.RuntimeId);
                return;
            }
            if (completion != Completion.Replay && completion != Completion.Ready) return;
            if (paused || animation.Animator.speed == 0 || !animation.ReachedEnd) return;
            if (completion == Completion.Replay)
            {
                PlayNpc(animation.CurrentClip, Completion.Replay, 0);
                return;
            }
            if (!PlayNpc("ready", Completion.Loop, .2f, TutorialNpcPose.Rest) &&
                !PlayNpc("stand1", Completion.Loop, .2f, TutorialNpcPose.Rest)) completion = Completion.Hold;
        }

        public void Initialize(TutorialController owner, TutorialActorDefinition definition, TutorialCinematicEffects effects)
        {
            Owner = owner; Definition = definition; Effects = effects;
            animation = GetComponent<NativeNpcAnimator>();
            animation.TutorialEvents = this;
            foreach (var binding in definition.Textures) SetTexture(binding.Material, binding.Texture);
        }
        void SetTexture(string materialName, Texture texture)
        {
            var block = new MaterialPropertyBlock();
            foreach (var renderer in GetComponentsInChildren<Renderer>(true))
                for (int i = 0; i < renderer.sharedMaterials.Length; i++)
                    if (renderer.sharedMaterials[i] && renderer.sharedMaterials[i].name == materialName)
                    {
                        WorldNpcSkins.GetSurfaceProperties(renderer, i, block);
                        block.SetTexture("_MainTex", texture);
                        renderer.SetPropertyBlock(block, i); block.Clear();
                    }
        }
        internal void ApplyAttachedEffect(string parameter)
        {
            if (Effects) Effects.AttachAnimationEffect(transform, parameter);
        }
        internal void ApplyParticleEffect(string parameter)
        {
            if (Effects) Effects.AttachRootAnimationEffect(transform, int.Parse(parameter));
        }
        internal void ApplyAnimationSound(string parameter, int mobType)
        {
            var sound = Definition?.AnimationSounds.FirstOrDefault(s => s.Cue == parameter);
            if (sound == null || sound.Variants.Length == 0) throw new InvalidOperationException("Unprepared animation sound: " + parameter);
            var clip = sound.SelectClip(Owner && Owner.VoiceRussian);
            PlayAnimationSound(clip, mobType);
        }

        internal void PlayAnimationSound(AudioClip clip, int mobType)
        {
            if (clip && Owner) Owner.PlayAnimationSound(clip, transform.position, NativeNpcAnimator.SoundGain(Definition.Hostile, 1), mobType);
        }
    }
}

using System;
using UnityEngine;

namespace FFOne.Tutorial
{
    [CreateAssetMenu(menuName = "FFOne/Tutorial content")]
    public sealed class TutorialContent : ScriptableObject
    {
        // Retained for serialized compatibility. Runtime streams the authored map_01_01 scene.
        public GameObject World;
        public Material Skybox;
        public GameObject LessonBarrier;
        public GameObject ButtercupNano;
        public TutorialCinematicStage[] Cinematics = Array.Empty<TutorialCinematicStage>();
        public TutorialActorDefinition[] Actors = Array.Empty<TutorialActorDefinition>();
        public TutorialAudioDefinition[] Audio = Array.Empty<TutorialAudioDefinition>();
    }

    [Serializable]
    public sealed class TutorialActorDefinition
    {
        public int NpcType, MaxHp, Style, Class;
        public int CompanionNanoId;
        internal bool Hostile => NpcType is >= 2674 and <= 2678;
        public string Name;
        public float Scale = 1, AttackRange, Height, Radius;
        public float WalkAnimationSpeed = 1, RunAnimationSpeed = 1;
        public GameObject Model;
        public TutorialTextureBinding[] Textures = Array.Empty<TutorialTextureBinding>();
        public TutorialAnimationSound[] AnimationSounds = Array.Empty<TutorialAnimationSound>();
        public TutorialFaceTexture[] Faces = Array.Empty<TutorialFaceTexture>();
    }

    [Serializable] public sealed class TutorialTextureBinding { public string Material; public Texture2D Texture; }
    [Serializable]
    public sealed class TutorialAnimationSound
    {
        public string Cue;
        public AudioClip[] Variants, RussianVariants;

        internal AudioClip SelectClip(bool russian)
        {
            if (Variants == null || Variants.Length == 0) return null;
            int index = UnityEngine.Random.Range(0, Variants.Length);
            return russian && RussianVariants != null && index < RussianVariants.Length && RussianVariants[index]
                ? RussianVariants[index] : Variants[index];
        }

        internal static void ConfigureSpatialAudio(AudioSource source, float range, float cameraOffset)
        {
            // The listener rides the camera even when distance is measured from the player.
            source.spatialBlend = 1;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.dopplerLevel = 0;
            source.minDistance = 2 + cameraOffset;
            source.maxDistance = range + cameraOffset;
        }
    }
    [Serializable] public sealed class TutorialFaceTexture { public string Name; public Texture2D Texture; }

    [Serializable]
    public sealed class TutorialAudioDefinition
    {
        public string Cue, Category;
        public AudioClip English, Russian;
    }

    internal enum TutorialNpcPose { Rest, Locomotion, Forced, Paused }

    public sealed class TutorialActor : MonoBehaviour
    {
        public int RuntimeId, NpcType, Hp, MaxHp, Style, Class;
        public bool IsScenery => NpcType == 2968;
        public bool Hostile, Damaged, Invulnerable, ForceUpdate;
        internal bool HiddenMarker, IsFusionPortal;
        internal World.WorldNpcDefinition Definition;
        internal BoxCollider Body;
        internal float DialogueDistanceScale = 1;
        public string DisplayName;
        public float StunUntil;
        internal FFOne.World.NativeBuffPresentation Status;
        public float AttackRange, Height, Radius, VerticalVelocity;
        internal float AttackDelay;
        internal Characters.PlayerContactShadow ContactShadow;
        internal TutorialAnimationEffectReceiver[] Animations;
        internal Transform MissionIconAnchor;
        internal Transform HeadBone;
        internal TutorialNpcPose AnimationPose;
    }
}

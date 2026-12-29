using System;
using System.Collections.Generic;
using FFOne.Content;
using FFOne.Tutorial;
using UnityEngine;
using UnityEngine.Rendering;

namespace FFOne.World
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-120)] // Launchers cache their ES461 renderers on enable.
    public sealed class WorldSceneEffect : MonoBehaviour
    {
        [Serializable]
        public struct Particle
        {
            public NativeWorldParticleDefinition Definition;
            public NativeEffectKey[] Keys;
        }

        [Serializable]
        public struct Element
        {
            public TutorialEffectPlayback Definition;
            public Vector3 Position;
            public Quaternion Rotation;
            public float Scale;
        }

        public uint Seed = 2166136261;
        public float MaximumTimer;
        public bool DisableUpdate;
        public bool ConformToScale;
        public Particle[] Particles = Array.Empty<Particle>();
        public Element[] Elements = Array.Empty<Element>();
        public AnimationClip SpinClip;
        public Transform[] SpinTargets = Array.Empty<Transform>();

        WorldEffectParticles particles;
        WorldStreamer stream;
        Camera view;
        Transform visuals, spinSample;
        Quaternion[] spinRotations;

        internal bool Ready { get; private set; }
        internal int ActiveParticles => particles?.ParticleCount ?? 0;
        internal int RetainedExpiredParticles => particles?.RetainedExpiredParticles ?? 0;
        internal int ParticleBudgetDeferrals => particles?.BudgetDeferrals ?? 0;
        internal int ParticleEmitterBindings => particles?.Bindings ?? 0;
        internal int ElementEffectBindings { get; private set; }
        internal IEnumerable<NativeWorldParticleDefinition> Definitions =>
            particles?.Definitions ?? Array.Empty<NativeWorldParticleDefinition>();

        void Awake()
        {
            if (SpinTargets.Length == 0) return;
            if (!SpinClip) throw new InvalidOperationException("Missing rotation clip on " + name);
            spinSample = new GameObject("Motion sample").transform;
            spinSample.SetParent(transform, false);
            spinRotations = new Quaternion[SpinTargets.Length];
            for (int i = 0; i < SpinTargets.Length; i++)
            {
                WorldObjectRange.MarkDynamic(SpinTargets[i]);
                spinRotations[i] = SpinTargets[i].rotation;
            }
        }

        void OnEnable()
        {
            stream = WorldStreamer.ForScene(gameObject.scene);
            view = stream && stream.View ? stream.View : Camera.main;
            if (visuals)
            {
                // Preserve the launcher and billboard references across disable/enable.
                if (!visuals.gameObject.activeSelf) visuals.gameObject.SetActive(true);
            }
            else if (Particles.Length != 0 || Elements.Length != 0) CreateVisuals();
            Ready = true;
        }

        void CreateVisuals()
        {
            visuals = new GameObject("Visuals").transform;
            visuals.SetParent(transform, false);
            try
            {
                particles = new WorldEffectParticles();
                particles.Bind(this, visuals, view);
                foreach (var element in Elements)
                {
                    WorldEffectElements.Spawn(element, visuals, particles, Seed, view);
                    ElementEffectBindings++;
                }
            }
            catch
            {
                // A failed binding must not become a ready, partial effect on re-enable.
                DiscardVisuals();
                throw;
            }
        }

        void Update()
        {
            if (!Ready) return;
            if (particles != null && particles.HasSystems)
            {
                if (stream && stream.View) view = stream.View;
                else if (!view) view = WorldStreamer.ViewFor(gameObject.scene);
                particles.Advance(Time.deltaTime, Time.frameCount, view, stream ? stream.ParticleQuality : 2);
            }
            if (!spinSample) return;
            spinSample.localRotation = Quaternion.identity;
            SpinClip.SampleAnimation(spinSample.gameObject, Mathf.Repeat(WorldSimulationClock.Seconds, 4));
            for (int i = 0; i < SpinTargets.Length; i++)
                if (SpinTargets[i]) SpinTargets[i].rotation = spinSample.localRotation * spinRotations[i];
        }

        void LateUpdate()
        {
            if (Ready && particles != null && particles.HasSystems) particles.Emit();
        }

        void OnDisable()
        {
            Ready = false;
            particles?.Stop();
            if (visuals && gameObject.activeInHierarchy) visuals.gameObject.SetActive(false);
            if (!spinSample) return;
            for (int i = 0; i < SpinTargets.Length; i++)
                if (SpinTargets[i]) SpinTargets[i].rotation = spinRotations[i];
        }

        void OnDestroy()
        {
            DiscardVisuals();
            if (spinSample && gameObject.activeInHierarchy && gameObject.scene.isLoaded)
                CoreUtils.Destroy(spinSample.gameObject);
        }

        void DiscardVisuals()
        {
            particles = null;
            ElementEffectBindings = 0;
            if (visuals && gameObject.activeInHierarchy && gameObject.scene.isLoaded)
                CoreUtils.Destroy(visuals.gameObject);
            visuals = null;
        }
    }
}

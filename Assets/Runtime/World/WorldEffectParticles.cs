using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Tutorial;
using UnityEngine;

namespace FFOne.World
{
    internal sealed class WorldEffectParticles
    {
        const int MaximumStreamedParticles = 2048;
        const int ExpiredRemovalsPerFrame = 32;
        const float FarMargin = 32;
        static int budgetFrame = -1, removals;
        static readonly List<Emitter> requests = new();
        internal static int BudgetParticles { get; private set; }

        readonly List<Emitter> emitters = new();
        internal IEnumerable<NativeWorldParticleDefinition> Definitions => emitters.Select(emitter => emitter.Definition);
        internal int Bindings { get; private set; }
        internal bool HasSystems => emitters.Count != 0;
        internal int ParticleCount { get; private set; }
        internal int BudgetDeferrals { get; private set; }
        internal int RetainedExpiredParticles { get; private set; }

        sealed class Emitter
        {
            internal NativeWorldParticleDefinition Definition;
            internal ParticleSystem System;
            internal Transform Transform;
            internal NativeEffectKey[] Keys;
            internal float MaximumTimer, Age, Timer, Interval, InitialTimer;
            internal int BurstCount, Expired, Order, Grant;
            internal float Priority;
            internal Vector3 Translation;
            internal bool DisableUpdate, Persistent, Requested, HalfRate;
        }

        internal void Bind(WorldSceneEffect effect, Transform root, Camera view)
        {
            float scale = effect.ConformToScale ? Mathf.Abs(root.lossyScale.x) : 1;
            for (int i = 0; i < effect.Particles.Length; i++)
            {
                var particle = effect.Particles[i];
                BindEmitter(particle.Definition, root, particle.Keys, effect.MaximumTimer,
                    effect.DisableUpdate, scale, effect.Seed, i, view);
            }
        }

        internal void BindElement(TutorialEffectPlayback definition, Transform root, uint seed, Camera view)
        {
            for (int i = 0; i < definition.ElementParticles.Length; i++)
            {
                var particle = definition.ElementParticles[i];
                if (!particle) throw new InvalidDataException("Missing particle on " + definition.name);
                BindEmitter(particle, root, particle.Keys, definition.MaximumTimer, definition.DisableUpdate,
                    Mathf.Abs(root.lossyScale.x), seed, i, view);
            }
        }

        void BindEmitter(NativeWorldParticleDefinition definition, Transform root, NativeEffectKey[] keys,
            float maximumTimer, bool disableUpdate, float scale, uint seed, int index, Camera view)
        {
            if (!definition) throw new InvalidDataException("Missing world particle definition");
            var prefab = definition.Prefab;
            var material = definition.WorldMaterial;
            if (!prefab || !material || keys == null || keys.Length == 0)
                throw new InvalidDataException("Incomplete world particle " + definition.Id);

            // The portrait is a fixed socket on an upright billboard. Keep the
            // original animated particle as a fallback on unsupported devices.
            if (definition.Billboard && definition.Billboard.sharedMaterial.shader.isSupported)
            {
                var portrait = UnityEngine.Object.Instantiate(definition.Billboard, root, false);
                portrait.transform.localPosition = keys[0].Translation;
                WorldBillboard.Attach(portrait.transform, 1, view);
                Bindings++;
                return;
            }

            // World cells share a budget. Read the burst from the prefab, then admit it
            // explicitly on the instance after all cells have released expired particles.
            var emission = prefab.emission;
            if (!emission.enabled || emission.burstCount == 0) return;
            var burst = emission.GetBurst(0);
            float interval = burst.cycleCount != 1 ? burst.repeatInterval :
                prefab.main.loop ? prefab.main.duration : float.PositiveInfinity;
            float initialTimer = interval - burst.time;
            bool persistent = prefab.main.startLifetime.constant >= 300 && interval >= 300 &&
                burst.count.constant == 1;
            bool hologram = persistent && prefab.textureSheetAnimation.enabled;

            var system = NativeParticleEmitter.Spawn(prefab, root, scale);
            system.name = "Particle " + prefab.name;
            system.transform.localPosition = keys[0].Translation;
            system.randomSeed = Seed(seed, definition.Id + index);
            emission = system.emission;
            emission.enabled = false;
            // The overhead warp spiral and portraits are single persistent cards.
            // Keep their encoded neutral tint through the doubled particle stage.
            NativeParticleEmitter.ApplyMaterial(system, material, true, persistent, hologram);
            system.Simulate(0, false, true, false);
            emitters.Add(new Emitter
            {
                Definition = definition, System = system, Transform = system.transform, Keys = keys, Translation = keys[0].Translation,
                MaximumTimer = maximumTimer, DisableUpdate = disableUpdate, Persistent = persistent,
                BurstCount = Mathf.CeilToInt(burst.count.constant), Interval = interval,
                InitialTimer = initialTimer, Timer = initialTimer
            });
            Bindings++;
        }

        // Continue the placement's FNV-1a seed so that renaming the object keeps the same burst.
        static uint Seed(uint hash, string value)
        {
            unchecked
            {
                foreach (char c in value) hash = (hash ^ c) * 16777619;
                return hash;
            }
        }

        // Each effect simulates its own systems during Update. Only the released
        // slots and the priority of pending bursts are shared by streamed scenes.
        internal void Advance(float delta, int frame, Camera view, int quality)
        {
            if (budgetFrame != frame)
            {
                budgetFrame = frame;
                removals = ExpiredRemovalsPerFrame;
                requests.Clear();
            }
            foreach (var emitter in emitters)
            {
                if (!emitter.System) continue;
                float emissionStep = delta;
                if (emitter.Definition.WindDrift > 0 && WorldWind.Enabled)
                {
                    float speed = WorldWind.Speed;
                    emissionStep = speed < .001f ? 0 : delta * Mathf.Min(1, speed);
                    if (emissionStep > 0) ApplyWind(emitter, delta);
                }
                // Wind controls drift and new bursts. Live particles still fall and expire in calm air.
                int expired = Step(emitter.System, delta);
                int released = Math.Min(removals, emitter.Expired + expired);
                ParticleCount -= expired;
                RetainedExpiredParticles += expired - released;
                emitter.Expired += expired - released;
                BudgetParticles -= released;
                removals -= released;
                if (emissionStep <= 0) continue;

                emitter.Age += emissionStep;
                bool emit = emitter.DisableUpdate ||
                    NativeParticleEmitter.Sample(emitter.Keys, emitter.Age, emitter.MaximumTimer, out emitter.Translation);
                if (!emit || quality == 0 && !emitter.Persistent) continue;
                if (emitter.Timer + emissionStep < emitter.Interval)
                {
                    emitter.Timer += emissionStep * (quality == 3 && !emitter.Persistent ? 1.25f : 1);
                    continue;
                }

                // Preserve a due burst until the emitter is within viewing range.
                if (!view) continue;
                float distance = (emitter.Transform.position - view.transform.position).sqrMagnitude;
                float radius = view.farClipPlane + FarMargin;
                emitter.HalfRate = !emitter.Persistent && quality == 1;
                if (emitter.HalfRate) radius *= .5f;
                if (distance > radius * radius) continue;
                emitter.Priority = emitter.Persistent ? -.5f : distance;
                emitter.Order = requests.Count;
                emitter.Requested = true;
                requests.Add(emitter);
            }
        }

        ParticleSystem.Particle[] advected = Array.Empty<ParticleSystem.Particle>();

        void ApplyWind(Emitter emitter, float delta)
        {
            int count = emitter.System.particleCount;
            if (count == 0 || delta <= 0) return;
            if (advected.Length < count) advected = new ParticleSystem.Particle[Mathf.NextPowerOfTwo(count)];
            var displacement = WorldWind.Velocity * (delta * emitter.Definition.WindDrift);
            if (emitter.System.main.simulationSpace == ParticleSystemSimulationSpace.Local)
                displacement = emitter.Transform.InverseTransformVector(displacement);
            count = emitter.System.GetParticles(advected);
            for (int i = 0; i < count; i++) advected[i].position += displacement;
            emitter.System.SetParticles(advected, count);
        }

        // All Update calls finish before the first LateUpdate. Reserve slots by
        // distance so Unity's component execution order cannot starve nearby effects.
        static void AllocateBursts()
        {
            requests.Sort((a, b) => a.Priority == b.Priority ? a.Order.CompareTo(b.Order) : a.Priority.CompareTo(b.Priority));
            int available = MaximumStreamedParticles - BudgetParticles;
            foreach (var request in requests)
            {
                // Persistent portraits always receive their single particle, even
                // when the ordinary streamed budget is temporarily exhausted.
                int count = request.Persistent ? request.BurstCount : Math.Min(request.BurstCount, Math.Max(0, available));
                request.Grant = request.HalfRate ? (count + 1) / 2 : count;
                available -= request.Grant;
            }
            requests.Clear();
        }

        internal void Emit()
        {
            if (requests.Count > 0) AllocateBursts();
            foreach (var emitter in emitters)
            {
                if (!emitter.System) continue;
                if (emitter.Requested)
                {
                    emitter.Requested = false;
                    if (emitter.Grant == 0) BudgetDeferrals++;
                    else
                    {
                        emitter.Timer = 0;
                        int before = emitter.System.particleCount;
                        emitter.System.Emit(emitter.Grant);
                        int added = emitter.System.particleCount - before;
                        ParticleCount += added;
                        BudgetParticles += added;
                    }
                }
                // The new script position applies to the next frame's burst.
                if (!emitter.DisableUpdate) emitter.Transform.localPosition = emitter.Translation;
            }
        }

        internal static int Step(ParticleSystem system, float delta)
        {
            if (delta <= 0) return 0;
            int before = system.particleCount;
            // Keep the accepted single force integration step even on long frames.
            float previous = Time.maximumParticleDeltaTime;
            try
            {
                if (delta > previous) Time.maximumParticleDeltaTime = delta;
                system.Simulate(delta, false, false, false);
            }
            finally
            {
                if (delta > previous) Time.maximumParticleDeltaTime = previous;
            }
            return before - system.particleCount;
        }

        internal void Stop()
        {
            BudgetParticles -= ParticleCount + RetainedExpiredParticles;
            ParticleCount = 0;
            RetainedExpiredParticles = 0;
            foreach (var emitter in emitters)
            {
                if (emitter.Requested) requests.Remove(emitter);
                emitter.Requested = false;
                emitter.Expired = 0;
                emitter.Age = 0;
                if (!emitter.System) continue;
                emitter.System.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                emitter.Timer = emitter.InitialTimer;
                emitter.Transform.localPosition = emitter.Translation = emitter.Keys[0].Translation;
            }
        }
    }
}

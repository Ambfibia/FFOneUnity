using FFOne.World;
using UnityEngine;
using UnityEngine.Timeline;

namespace FFOne.Tutorial
{
    // Control clips own their prefab instances and simulate the particles.
    // Sample the mesh animation, material curves and emitter offsets at the
    // same local time, including after a cut or a backwards seek in Timeline.
    public sealed partial class TutorialEffectPlayback : ITimeControl
    {
        TutorialCinematicStage timelineStage;
        Animation[] timelineAnimations;

        void ITimeControl.OnControlTimeStart()
        {
            if (!timelineStage)
            {
                if (assets != null || (gameObject.hideFlags & HideFlags.DontSaveInEditor) == 0) return;
                timelineStage = GetComponentInParent<TutorialCinematicStage>(true);
                if (!timelineStage) return;
                var definition = TutorialEffectAssets.FromDefinition(this, defaultModel: true);
                Initialize(definition, transform.lossyScale.x, timelineStage.Shot);
                timelineAnimations = Model ? Model.GetComponentsInChildren<Animation>(true) : System.Array.Empty<Animation>();
                // Positive timers stop emission but leave the last particles alive.
                if (!DisableUpdate && MaximumTimer > 0)
                    foreach (var emitter in emitters)
                    {
                        var main = emitter.System.main;
                        if (!main.loop) continue;
                        emitter.System.Stop(false, ParticleSystemStopBehavior.StopEmittingAndClear);
                        main.loop = false;
                        main.duration = MaximumTimer;
                    }
            }
            if (Id == 739) timelineStage.DexterHologram = transform;
        }

        void ITimeControl.SetTime(double time)
        {
            if (!timelineStage) return;
            age = (float)time;
            bool visible = DisableUpdate || MaximumTimer <= 0 || age <= MaximumTimer;
            if (Model && Model.activeSelf != visible) Model.SetActive(visible);
            foreach (var animation in timelineAnimations)
            {
                var clip = animation.clip;
                if (!clip || clip.length <= 0) continue;
                float local = animation.wrapMode == WrapMode.Loop ? age % clip.length : Mathf.Min(age, clip.length);
                clip.SampleAnimation(animation.gameObject, local);
            }
            FaceCamera();
            AnimateMaterials();
            foreach (var emitter in emitters)
            {
                bool emit = emitter.Keys[0].Emit;
                if (!DisableUpdate)
                {
                    emit = NativeParticleEmitter.Sample(emitter.Keys, age, MaximumTimer, out var translation);
                    emitter.Transform.localPosition = translation;
                }
                if (emit && emitter.AttachedCard && emitter.System.particleCount == 0) emitter.System.Emit(1);
            }
        }

        void ITimeControl.OnControlTimeStop()
        {
            if (this && timelineStage && timelineStage.DexterHologram == transform)
                timelineStage.DexterHologram = null;
        }
    }
}

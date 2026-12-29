#if UNITY_EDITOR || DEBUG
using System;
using System.IO;
using System.Linq;
using FFOne.World;
using FFOne.Content;
using FFOne.Tutorial;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.UI
{
    public sealed partial class FrontendRecoverySmoke
    {
        [Serializable] sealed class NativeEnvironmentEvidence
        {
            public int cells, particleSystems, liveParticles, expiredBudget, transformChannels, platforms, clips;
            public string[] emitterNames;
            public int publishedEffects, legacyEffectDocuments;
        }
        void VerifyNativeEnvironment(Scene[] cells)
        {
            T[] Active<T>() where T : Behaviour => cells.SelectMany(c => c.GetComponentsInChildren<T>())
                .Where(component => component.isActiveAndEnabled).ToArray();
            var animations = Active<WorldSceneAnimation>();
            var platforms = Active<MovingWorldPlatform>();
            var effects = Active<WorldSceneEffect>();
            Require(animations.All(a => a.Ready) && platforms.All(p => p.Ready) && effects.All(e => e.Ready) &&
                Active<WorldBillboard>().All(b => b.Ready) && Active<WorldBarrierPanel>().All(b => b.Ready),
                "A world component did not finish starting.");
            var clips = animations.SelectMany(a => a.Clip.Channels).Select(channel => channel.Clip)
                .Concat(platforms.Select(p => p.Clip))
                .Concat(effects.Where(e => e.SpinTargets.Length > 0).Select(e => e.SpinClip))
                .Distinct().ToArray();
            Require(clips.All(clip => clip), "Missing world animation clip.");
            var systems=cells.SelectMany(c=>c.GetComponentsInChildren<ParticleSystem>(true)).ToArray();
            int bindings = effects.Sum(e => e.Definitions.Count());
            Require(bindings>0 && systems.Length>=bindings,"World emitters have no native ParticleSystems.");
            foreach(var system in systems)
            {
                Require(!system.GetComponent<MeshFilter>(),"An ordinary emitter still owns a procedural mesh.");
                var renderer=system.GetComponent<ParticleSystemRenderer>();
                Require(renderer && renderer.sharedMaterial && renderer.sharedMaterial.shader.isSupported,"A native particle renderer has no supported shader.");
            }
            var legacy=Resources.FindObjectsOfTypeAll<NativeDataDocument>().Where(d=>d.Identity.EndsWith(".closure.json",StringComparison.Ordinal)).ToArray();
            Require(legacy.Length==0,"Runtime loaded a legacy VFX closure payload: "+string.Join(",",legacy.Select(d=>d.Identity)));
            Require(cells.SelectMany(c => c.GetComponentsInChildren<WorldSceneEffect>(true))
                .All(e => e.Particles.All(p => p.Definition) && e.Elements.All(p => p.Definition)),
                "Missing world effect definition.");
            var evidence=new NativeEnvironmentEvidence {
                publishedEffects = Resources.FindObjectsOfTypeAll<TutorialEffectPlayback>().Count(effect => !effect.gameObject.scene.IsValid()),
                legacyEffectDocuments = legacy.Length,
                cells=cells.Length, particleSystems=systems.Length, liveParticles=systems.Sum(s=>s.particleCount),
                expiredBudget = effects.Sum(e => e.RetainedExpiredParticles), transformChannels = animations.Sum(a => a.TransformChannels),
                platforms = platforms.Sum(p => p.Models.Length),
                clips = clips.Length,
                emitterNames=systems.Where(s=>s.particleCount>0).Select(s=>s.name).Distinct().OrderBy(n=>n).ToArray()
            };
            Require(evidence.clips>0 && evidence.transformChannels>0,"Native environment animation was not bound.");
            Require(evidence.liveParticles>0,"Native world emitters produced no live particles.");
            File.WriteAllText(Path.Combine(output,"native-environment.json"),JsonUtility.ToJson(evidence,true));
            Debug.Log($"NATIVE ENVIRONMENT PASSED: {evidence.particleSystems} ParticleSystems; {evidence.liveParticles} live particles; {evidence.clips} AnimationClips; {evidence.transformChannels} TRS channels.");
        }
    }
}
#endif

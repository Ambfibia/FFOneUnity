using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class TutorialCinematicEffectTrackTests
    {
        static TutorialCinematicStage InstantiateStage(TutorialScene scene)
        {
            var content = ContentAssets.Load<TutorialContent>("Tutorial/Content");
            var stage = Object.Instantiate(content.Cinematics.Single(s => s.Scene == scene));
            foreach (var animator in stage.GetComponentsInChildren<Animator>(true)) animator.fireEvents = false;
            return stage;
        }

        [TestCase(TutorialScene.BasicMove, 372, 18.95, 4)]
        [TestCase(TutorialScene.BasicCombatA, 742, 6.5, 1)]
        [TestCase(TutorialScene.InfectionC, 705, 2.25, 1)]
        [TestCase(TutorialScene.NanoPowerB, 739, 23, 1)]
        [TestCase(TutorialScene.NanoPowerB, 741, 43, 1)]
        public void ControlTracksRestoreOnlyTheVisibleEffectInstances(TutorialScene scene, int id, double time, int count)
        {
            var stage = InstantiateStage(scene);
            try
            {
                var controls = stage.Timeline.GetOutputTracks().OfType<ControlTrack>()
                    .SelectMany(track => track.GetClips()).Select(clip => (ControlPlayableAsset)clip.asset).ToArray();
                Assert.That(controls, Is.Not.Empty);
                foreach (var clip in controls)
                {
                    Assert.That(clip.prefabGameObject.GetComponent<TutorialEffectPlayback>(), Is.Not.Null);
                    Assert.That(clip.sourceGameObject.Resolve(stage.Director), Is.Not.Null);
                }

                void Scrub(double at, int expected)
                {
                    stage.Director.time = at;
                    stage.Director.Evaluate();
                    var visible = stage.GetComponentsInChildren<TutorialEffectPlayback>().Where(fx => fx.Id == id).ToArray();
                    Assert.That(visible, Has.Length.EqualTo(expected), $"ES{id} at {at}s");
                    if (expected > 0 && id == 742)
                        Assert.That(visible[0].transform.parent.parent.name, Is.EqualTo("Bip01 L Hand"));
                    if (expected > 0 && id == 739)
                        Assert.That(stage.DexterHologram, Is.SameAs(visible[0].transform));
                    if (at == 0 || at >= 40.65) Assert.That(stage.DexterHologram, Is.Null);
                }

                Scrub(time, count);
                Scrub(0, 0);
                Scrub(time, count);
            }
            finally
            {
                stage.Director.Stop();
                Object.DestroyImmediate(stage.gameObject);
            }
        }

        [TestCase(TutorialScene.BasicCombatB, 6.3)]
        [TestCase(TutorialScene.InfectionC, 1)]
        public void ManualEvaluationFiresOneProjectilePairAndSkipCleansBothTrails(TutorialScene scene, double start)
        {
            var stage = InstantiateStage(scene);
            var host = new GameObject("Cinematic effects test");
            var state = Random.state;
            try
            {
                var owner = host.AddComponent<TutorialController>();
                var effects = host.AddComponent<TutorialCinematicEffects>();
                effects.Initialize(stage.Shot);
                typeof(TutorialController).GetField("effects", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(owner, effects);
                typeof(TutorialController).GetProperty(nameof(owner.Player)).SetValue(owner, host.transform);
                stage.PrepareEffects(owner);
                stage.PresentEffects(start - .1);
                Assert.That(effects.NativeProjectileTrailsSpawned, Is.Zero);
                stage.PresentEffects(start + .1);
                stage.PresentEffects(start + .2);
                Assert.That(effects.NativeProjectileTrailsSpawned, Is.EqualTo(2));
                Assert.That(host.GetComponentsInChildren<TutorialOniProjectile>(), Has.Length.EqualTo(2));
                // Edit Mode can omit OnDestroy for runtime-only components.
                foreach (var fx in host.GetComponentsInChildren<TutorialEffectPlayback>()) fx.Trail?.Dispose();
                stage.ReleaseEffects(true);
                Assert.That(host.GetComponentsInChildren<TutorialOniProjectile>(), Is.Empty);
            }
            finally
            {
                Random.state = state;
                foreach (var fx in host.GetComponentsInChildren<TutorialEffectPlayback>()) fx.Trail?.Dispose();
                Object.DestroyImmediate(host);
                Object.DestroyImmediate(stage.gameObject);
            }
        }
    }
}

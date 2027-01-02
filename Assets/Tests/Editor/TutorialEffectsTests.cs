using ContentPaths = FFOne.Content.ContentPaths;
using System.Linq;
using System.Reflection;
using FFOne.Tutorial;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class TutorialEffectsTests
    {
        const string ContentPath = "Assets/Data/Catalogs/TutorialContent.asset";

        [Test]
        public void MeshMaterialFallsBackWhenTheOverrideIsDestroyed()
        {
            var owner = new GameObject("Effect material test");
            var source = new Material(Shader.Find("Hidden/InternalErrorShader")) { name = "Surface" };
            var replacement = new Material(source);
            try
            {
                var effect = owner.AddComponent<TutorialEffectPlayback>();
                var binding = new Content.NativeEffectMeshMaterial { SourceName = source.name };
                effect.MeshMaterials = new[] { binding };
                using var assets = TutorialEffectAssets.FromDefinition(effect);
                Assert.AreSame(source, assets.MeshMaterial(source));
                binding.Material = replacement;
                Assert.AreSame(replacement, assets.MeshMaterial(source));
                Object.DestroyImmediate(replacement);
                Assert.AreSame(source, assets.MeshMaterial(source));
            }
            finally
            {
                if (replacement) Object.DestroyImmediate(replacement);
                Object.DestroyImmediate(source);
                Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void MovementAndCombatUseTheScrollingGlassDome()
        {
            var content = AssetDatabase.LoadAssetAtPath<TutorialContent>(ContentPath);
            var dome = content.LessonBarrier;
            Assert.That(dome, Is.Not.Null);
            Assert.IsEmpty(dome.GetComponentsInChildren<Collider>(true));
            var surface = dome.GetComponentsInChildren<MeshRenderer>().Single();
            var material = surface.sharedMaterial;
            Assert.That(material.name, Is.EqualTo("etc_domeglass_04-01 - default-etc_domglass.dds"));
            Assert.That(material.mainTexture.name, Is.EqualTo("DomeGlass_Albedo"));
            Assert.That(material.mainTexture.wrapMode, Is.EqualTo(TextureWrapMode.Repeat));
            // Tutorial #1021 animates Line02's V offset one turn in 200 frames at 30 Hz.
            Assert.That(material.GetVector("_MainTexMotion"), Is.EqualTo(new Vector4(0, .15f, 0, 0)));
            Assert.IsFalse(ShaderUtil.ShaderHasError(material.shader));
        }

        [TestCase(0, 1, false)]
        [TestCase(0, 2, true)]
        [TestCase(0, 11, true)]
        [TestCase(1, 0, true)]
        [TestCase(1, 7, true)]
        [TestCase(1, 8, false)]
        [TestCase(2, 0, false)]
        public void DomeFollowsTheMovementAndCombatChapters(int chapter, int step, bool visible)
        {
            Assert.AreEqual(visible, TutorialController.ShowsLessonBarrier(TutorialStages.Get(chapter, step)));
        }

        [Test]
        public void FourthStandUsesBothPublishedPoisonEffects()
        {
            var shot = World.NativeCombatEffect.IdleSplash;
            var table = FFOne.Content.NativeData.Load("map/shared/projectiles/bullettable.closure").ToToken();
            var row = table.SelectToken("$..m_pBulletData")[shot.Id];
            Assert.AreEqual((int)row["m_iParticleScript"], shot.Particle);
            Assert.AreEqual((int)row["m_iSuccScript"], shot.Impact);
            Assert.AreEqual((float)row["m_fBulletModelScale"], shot.Scale);
            Assert.AreEqual((float)row["m_fSuccModelScale"], shot.ImpactScale);
            Assert.AreEqual((float)row["m_fMaxTimer"], shot.Lifetime);
            using var projectile = TutorialEffectAssets.Load(shot.Particle, null, true, true);
            using var splash = TutorialEffectAssets.Load(shot.Impact, null, false, true);
            Assert.AreEqual(1, projectile.Definition.Emitters.Length);
            Assert.AreEqual(3, splash.Definition.Emitters.Length);
            Assert.True(splash.Definition.Emitters.All(p => p.WorldMaterial && p.WorldMaterial.mainTexture));
        }

        [TestCase(2674)]
        [TestCase(2675)]
        [TestCase(2676)]
        public void CombatOffsetsRotateInParentSpaceOnTheReadyPose(int npcType)
        {
            var content = AssetDatabase.LoadAssetAtPath<TutorialContent>(ContentPath);
            var model = content.Actors.Single(actor => actor.NpcType == npcType).Model;
            var rigs = Enumerable.Range(0, 3).Select(_ => Object.Instantiate(model)).ToArray();
            try
            {
                var actors = rigs.Select(r => r.GetComponentInChildren<Content.NativeNpcAnimator>()).ToArray();
                var animator = actors[0].Animator;
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                Assert.That(animator.runtimeAnimatorController, Is.InstanceOf<AnimatorOverrideController>());
                var ready = actors[0].GetClip("ready", true);
                ready.SampleAnimation(actors[1].gameObject, 0);
                foreach (string name in new[] { "melee1", "melee2", "wound" })
                {
                    var delta = actors[0].GetClip(name, false);
                    float sample = delta.length * .57f;
                    delta.SampleAnimation(actors[2].gameObject, sample);
                    animator.Rebind();
                    Assert.True(actors[0].Play("ready", true, 0, true));
                    Assert.True(actors[0].Play(name, false, 0, true));
                    animator.Play("Motion.ready (Loop)", 0, 0);
                    animator.Play(Content.NativeNpcAnimator.ActionLayer(name) + "." + name, name == "wound" ? 2 : 1, .57f);
                    animator.Update(0);
                    var paths = AnimationUtility.GetCurveBindings(delta).Where(b => b.propertyName == "m_LocalRotation.x");
                    foreach (var binding in paths)
                    {
                        Quaternion Rotation(int i) => (binding.path.Length == 0 ? actors[i].transform :
                            actors[i].transform.Find(binding.path)).localRotation;
                        Assert.That(Quaternion.Angle(Rotation(0), Rotation(2) * Rotation(1)),
                            Is.LessThan(.25f), name + " " + binding.path);
                    }
                }
            }
            finally { foreach (var rig in rigs) Object.DestroyImmediate(rig); }
        }

        [Test]
        public void RequiredEffectAssetsHaveDistinctExactRoutes()
        {
            var paths = TutorialCinematicEffects.RequiredNativePaths().ToArray();
            // The shipped cutscenes include effects triggered by actor animation events.
            Assert.That(paths.Length, Is.EqualTo(45));
            Assert.That(paths, Does.Contain("map/shared/effects/es768.closure.json"));
            Assert.That(paths, Does.Contain("map/shared/effects/models/es751/npc_samuraijack_event_eff.glb"));
            Assert.That(paths.Distinct().Count(), Is.EqualTo(paths.Length));
            Assert.That(paths, Does.Contain("map/shared/effects/models/es742/T_electric gun.glb"));
            Assert.That(paths, Does.Contain("map/shared/projectiles/effects/models/es391/tail2.glb"));
        }

        [Test]
        public void ImportedTutorialEffectsDecodeTheirNativeTexturesAndControllers()
        {
            var owner = new GameObject("Tutorial effect decode test");
            try
            {
                var effects = owner.AddComponent<TutorialCinematicEffects>();
                foreach (int id in new[] { 10, 372, 668, 705, 739, 740, 741, 742, 750, 767, 771, 15, 391 })
                    Assert.DoesNotThrow(() => effects.Preload(id), "Native effect " + id);
                var particleShader = FFOne.Content.ContentAssets.Load<Shader>("Tutorial/Particle");
                Assert.That(particleShader, Is.Not.Null);
                Assert.That(ShaderUtil.ShaderHasError(particleShader), Is.False);
                var meshShader = Shader.Find("FFOne/NativeToon");
                Assert.That(ShaderUtil.ShaderHasError(meshShader), Is.False);
                var material = new Material(meshShader);
                try
                {
                    Assert.That(material.HasProperty("_MainTexRotation"), Is.True);
                    Assert.That(material.GetFloat("_MainTexRotation"), Is.Zero);
                }
                finally { Object.DestroyImmediate(material); }
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void ProjectileHeadsFaceTheViewAndCinematicCleanupRemovesTheTrails()
        {
            var owner = new GameObject("Tutorial projectile pair fixture");
            var cameraObject = new GameObject("Tutorial projectile view");
            try
            {
                var camera = cameraObject.AddComponent<Camera>();
                camera.transform.rotation = Quaternion.Euler(27, 65, 8);
                var effects = owner.AddComponent<TutorialCinematicEffects>();
                effects.Initialize(camera);
                effects.ProjectilePair(Vector3.zero, () => Vector3.forward, false);

                var projectiles = owner.GetComponentsInChildren<TutorialOniProjectile>();
                Assert.That(projectiles, Has.Length.EqualTo(2));
                foreach (var projectile in projectiles)
                {
                    projectile.transform.rotation = Quaternion.Euler(90, 17, 12);
                    Sample(projectile.GetComponent<TutorialEffectPlayback>());
                    var billboard = projectile.GetComponentsInChildren<Transform>()
                        .Single(node => node.name == "Plane01_BillboardCamera");
                    Assert.That(Vector3.Angle(billboard.forward, -camera.transform.forward), Is.LessThan(.05f));
                    Assert.That(projectile.GetComponentInChildren<LineRenderer>(), Is.Not.Null);
                }

                effects.ClearTracked();
                Assert.That(owner.GetComponentsInChildren<TutorialOniProjectile>(), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(cameraObject);
            }
        }

        [TestCase(30)]
        [TestCase(120)]
        public void FusionMatterTrailsPlayOnePickupOnArrival(int fps)
        {
            var owner = new GameObject("Tutorial pickup fixture");
            try
            {
                var effects = owner.AddComponent<TutorialCinematicEffects>();
                effects.Initialize(owner.AddComponent<Camera>());
                var target = Vector3.forward * 9;
                int pickups = 0;
                effects.ProjectilePair(Vector3.zero, () => target, false, () => pickups++);
                var trails = owner.GetComponentsInChildren<TutorialOniProjectile>();
                Assert.That(trails, Has.Length.EqualTo(2));
                foreach (var trail in trails) trail.Step(1f / fps);
                Assert.That(pickups, Is.Zero);
                target += Vector3.right;
                var pickup = target + Vector3.up * .8f;
                foreach (var trail in trails.Reverse())
                {
                    for (int i = 0; i < 5 * fps && trail.transform.position != pickup; i++) trail.Step(1f / fps);
                    Assert.That(trail.transform.position, Is.EqualTo(pickup));
                    Assert.That(pickups, Is.EqualTo(1));
                }
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void RemovingFlareReleasesItsMaterialCopiesEvenBeforeFirstActivation(bool active)
        {
            var owner = new GameObject("Flare preview");
            try
            {
                owner.SetActive(active);
                var effects = owner.AddComponent<TutorialCinematicEffects>();
                var flare = effects.Spawn(750, Vector3.zero);
                using var assets = TutorialEffectAssets.Load(750, null);
                var sources = assets.Emitters.Select(binding => binding.TutorialMaterial).ToArray();
                var copies = flare.GetComponentsInChildren<ParticleSystemRenderer>(true)
                    .Select(renderer => renderer.sharedMaterial).ToArray();
                Assert.That(copies, Has.Length.EqualTo(2));
                Assert.True(copies.All(copy => copy && !sources.Contains(copy)));

                Object.DestroyImmediate(flare);

                Assert.True(copies.All(copy => !copy));
                Assert.True(sources.All(source => source));
                Assert.AreEqual(active, owner.activeSelf);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void MovementFlaresRespectDepthAndDepartureFlashRemainsVisible()
        {
            var owner = new GameObject("Tutorial marker fixture");
            try
            {
                var effects = owner.AddComponent<TutorialCinematicEffects>();
                var flares = effects.Spawn(750, Vector3.zero).GetComponentsInChildren<ParticleSystemRenderer>();
                Assert.That(flares.Length, Is.EqualTo(2));
                foreach (var flare in flares)
                {
                    Assert.That(flare.sharedMaterial.GetInt("_DepthTest"), Is.EqualTo((int)UnityEngine.Rendering.CompareFunction.LessEqual));
                    Assert.That(flare.sharedMaterial.renderQueue, Is.LessThan((int)UnityEngine.Rendering.RenderQueue.Overlay));
                }
                var flash = effects.Spawn(394, Vector3.zero).GetComponentInChildren<ParticleSystemRenderer>();
                Assert.That(flash.sharedMaterial.GetInt("_DepthTest"), Is.EqualTo((int)UnityEngine.Rendering.CompareFunction.Always));
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [TestCase(672)]
        [TestCase(685)]
        public void ServiceIconFollowsTheSocketAndRenewsInTheExpiryFrame(int effect)
        {
            var owner = new GameObject("NPC socket");
            try
            {
                var icon = World.NativeCombatEffect.Spawn(owner.transform, effect, 1.5f, false, null, -1);
                var playback = icon.GetComponent<TutorialEffectPlayback>();
                var system = icon.GetComponentInChildren<ParticleSystem>();
                var particles = new ParticleSystem.Particle[1];
                Sample(playback);
                Assert.That(system.GetParticles(particles), Is.EqualTo(1));
                Assert.That(system.main.simulationSpace, Is.EqualTo(ParticleSystemSimulationSpace.Local));
                var initial = system.transform.TransformPoint(particles[0].position);
                owner.transform.position += Vector3.right;
                Sample(playback);
                Assert.That(system.GetParticles(particles), Is.EqualTo(1));
                var moved = system.transform.TransformPoint(particles[0].position);
                Assert.That(Vector3.Distance(moved, initial + Vector3.right), Is.LessThan(.001f));
                system.Simulate(1.1f, false, false, false);
                Assert.That(system.particleCount, Is.Zero);
                Sample(playback);
                Assert.That(system.particleCount, Is.EqualTo(1));
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void PersistentWaypointCardFollowsItsAttachedActor()
        {
            var owner = new GameObject("Tutorial waypoint fixture");
            var actor = new GameObject("Tutorial waypoint actor");
            try
            {
                var effects = owner.AddComponent<TutorialCinematicEffects>();
                var waypoint = effects.Spawn(668, actor.transform.position);
                waypoint.transform.SetParent(actor.transform, true);
                var playback = waypoint.GetComponent<TutorialEffectPlayback>();
                Sample(playback);
                var beacon = waypoint.GetComponentsInChildren<ParticleSystem>()
                    .Single(system => system.name == "Authored waypoint4");
                var particles = new ParticleSystem.Particle[1];
                Assert.That(beacon.GetParticles(particles), Is.EqualTo(1));
                Assert.That(beacon.main.simulationSpace, Is.EqualTo(ParticleSystemSimulationSpace.Local));
                var initial = beacon.transform.TransformPoint(particles[0].position);

                actor.transform.position = new Vector3(4, 2, -3);
                Sample(playback);
                Assert.That(beacon.GetParticles(particles), Is.EqualTo(1));
                var moved = beacon.transform.TransformPoint(particles[0].position);
                Assert.That(Vector3.Distance(moved, initial + actor.transform.position), Is.LessThan(.001f));
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(actor);
            }
        }

        [Test]
        public void NanoMissionPulseFollowsPlayerAndClearsWithTutorialEffects()
        {
            var owner = new GameObject("Tutorial mission completion fixture");
            var player = new GameObject("Tutorial player");
            try
            {
                player.transform.position = new Vector3(650, -82, 740);
                var effects = owner.AddComponent<TutorialCinematicEffects>();
                var effect = effects.PresentNanoMissionAccent(player.transform);
                Assert.That(effect.transform.parent, Is.EqualTo(player.transform));
                Assert.That(effect.transform.localPosition, Is.EqualTo(Vector3.zero));
                Assert.That(effect.GetComponent<TutorialEffectPlayback>(), Is.Not.Null);
                var emitters = effect.GetComponentsInChildren<Transform>().Where(child =>
                    child.name.StartsWith("Authored ")).ToArray();
                Assert.That(emitters, Has.Length.EqualTo(6));
                Assert.That(effect.GetComponentsInChildren<MeshFilter>(true), Has.Length.EqualTo(4));
                Assert.That(effect.GetComponentInChildren<Animation>(true).clip.name, Is.EqualTo("nif-default"));
                player.transform.position += Vector3.forward;
                Assert.That(effect.transform.position, Is.EqualTo(player.transform.position));
                effects.ClearTracked();
                Assert.That(effect == null, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(player);
            }
        }

        static void Sample(TutorialEffectPlayback playback) => typeof(TutorialEffectPlayback)
            .GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(playback, null);
    }
}

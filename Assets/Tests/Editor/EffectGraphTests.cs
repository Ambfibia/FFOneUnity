using System.IO;
using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class EffectGraphTests
    {
        static TutorialEffectPlayback Definition(int id) =>
            EffectPrefabs.Load(EffectPrefabs.Resource(id));

        [Test]
        public void NanoAndStatusEffectsUseOneNativePulsePerActivation()
        {
            var library = Resources.Load<WorldNanoEffectLibrary>("WorldNanoEffectLibrary");
            Assert.That(library.Effects, Is.Not.Empty);
            var catalog = GameplayUiCatalog.Load();
            var buffs = Enumerable.Range(1, 25).SelectMany(id => new[]
                { catalog.BuffEffect(id), catalog.BuffEffect(id, true) }).Where(id => id > 0).Distinct().Select(Definition);
            var impacts = NativeData.Object("effects/skill-hits/projectiles")["projectiles"]
                .SelectMany(row => new[] { (int)row["particle"], (int)row["impact"] })
                .Where(id => id > 0).Distinct().Select(id => WorldCombatEffects.Find(id));
            foreach (var effect in library.Effects.Concat(buffs).Concat(impacts).Distinct())
            {
                Assert.True(effect);
                Assert.That(effect.Accent, Is.TypeOf<ParticleSystemRenderer>(), effect.name);
                var pulse = effect.Accent.GetComponent<ParticleSystem>();
                Assert.True(pulse.main.playOnAwake && !pulse.main.loop, effect.name);
                Assert.AreEqual(ParticleSystemStopAction.Disable, pulse.main.stopAction);
                Assert.AreEqual(1, pulse.main.maxParticles);
                Assert.AreEqual("FFOne/Effects/AbilityPulse", effect.Accent.sharedMaterial.shader.name);
            }
        }

        [TestCase(865)]
        [TestCase(866)]
        public void MissionMarkersUseTheirAuthoredMeshes(int id)
        {
            var parent = new GameObject("Quest test");
            try
            {
                var icon = NativeCombatEffect.Spawn(parent.transform, id, 1, false, null, -1);
                Assert.That(icon.GetComponentsInChildren<ParticleSystem>(), Is.Empty);
                var mesh = icon.GetComponentInChildren<MeshRenderer>();
                Assert.True(mesh && mesh.sharedMaterial && mesh.GetComponent<MeshFilter>().sharedMesh);
                Assert.AreEqual("Marker", mesh.transform.parent.name);
                Assert.True(mesh.GetComponentInParent<Animation>().clip);
            }
            finally { Object.DestroyImmediate(parent); }
        }

        [TestCase("npc_portal_base")]
        [TestCase("npc_fusion_gate")]
        public void WorldGatesShareTheAnimatedPortalPrefab(string name)
        {
            var gate = AssetDatabase.LoadAssetAtPath<GameObject>($"Assets/Characters/NPCs/{name}/Prefabs/{name}.prefab");
            var field = gate.transform.Find("PortalField");
            Assert.True(PrefabUtility.IsPartOfPrefabInstance(field));
            Assert.AreEqual("FFOne/Effects/Portal", field.GetComponent<MeshRenderer>().sharedMaterial.shader.name);
            Assert.IsEmpty(field.GetComponentsInChildren<Collider>());
            var sparks = field.GetComponentInChildren<ParticleSystem>();
            Assert.True(sparks.main.loop && sparks.main.playOnAwake && sparks.emission.rateOverTime.constant > 0);
            Assert.AreEqual(ParticleSystemScalingMode.Hierarchy, sparks.main.scalingMode);
        }

        [Test]
        public void TutorialScalesThePortalAndUprightPortraitOnce()
        {
            var root = new GameObject("Portal test");
            try
            {
                var camera = root.AddComponent<Camera>();
                camera.enabled = false;
                camera.transform.rotation = Quaternion.Euler(25, 70, 0);
                var effects = root.AddComponent<TutorialCinematicEffects>();
                effects.Initialize(camera);
                var hologram = effects.Spawn(739, Vector3.zero, 2);
                typeof(TutorialEffectPlayback).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(hologram.GetComponent<TutorialEffectPlayback>(), null);
                var portrait = hologram.GetComponentsInChildren<MeshRenderer>()
                    .Single(r => r.sharedMaterial.shader.name == "FFOne/Effects/Hologram");
                var expected = Definition(739).Emitters.Single(e => e.Billboard).Billboard;
                Assert.AreSame(expected.sharedMaterial, portrait.sharedMaterial);
                Assert.That(portrait.transform.localScale, Is.EqualTo(expected.transform.localScale));
                Assert.That(Vector3.Angle(portrait.transform.forward,
                    Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up)), Is.LessThan(.1f));
                var portal = effects.Spawn(741, Vector3.zero, 2);
                var field = portal.GetComponentsInChildren<MeshRenderer>()
                    .Single(r => r.sharedMaterial.shader.name == "FFOne/Effects/Portal");
                Assert.AreEqual(Definition(741).Accent.transform.localScale, field.transform.localScale);
                Assert.True(field.GetComponentInChildren<ParticleSystem>());
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void HologramsUseOneMeshWithTheOriginalAtlas()
        {
            var portraits = AssetDatabase.FindAssets("t:NativeWorldParticleDefinition", new[] { "Assets/VFX" })
                .Select(guid => AssetDatabase.LoadAssetAtPath<NativeWorldParticleDefinition>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(definition => definition.Prefab.name.EndsWith("_hologram")).ToArray();
            Assert.That(portraits.Length, Is.EqualTo(6));
            foreach (var definition in portraits)
            {
                var root = new GameObject("Hologram");
                var effect = root.AddComponent<WorldSceneEffect>();
                try
                {
                    effect.Particles = new[]
                    {
                        new WorldSceneEffect.Particle
                        {
                            Definition = definition,
                            Keys = new[] { new NativeEffectKey { Emit = true } }
                        }
                    };
                    LifecycleTest.Invoke(effect, "Awake");
                    LifecycleTest.Invoke(effect, "OnEnable");
                    Assert.True(effect.Ready);
                    Assert.AreEqual(1, effect.ParticleEmitterBindings);
                    Assert.IsEmpty(root.GetComponentsInChildren<ParticleSystem>());
                    var mesh = root.GetComponentsInChildren<MeshRenderer>().Single();
                    Assert.AreSame(definition.WorldMaterial.mainTexture, mesh.sharedMaterial.mainTexture);
                    Assert.AreEqual(new Vector4(4, 2, 1, 0), mesh.sharedMaterial.GetVector("_Sheet"));
                    Assert.AreEqual("FFOne/Effects/Hologram", mesh.sharedMaterial.shader.name);
                }
                finally
                {
                    LifecycleTest.Invoke(effect, "OnDisable");
                    LifecycleTest.Invoke(effect, "OnDestroy");
                    Object.DestroyImmediate(root);
                }
            }
        }

        [TestCase("Portrait_dexter_hologram")]
        [TestCase("Portrait_t_dexter")]
        [TestCase("WarpAperture")]
        [TestCase("PortalField")]
        [TestCase("NanoImpact")]
        [TestCase("StatusGain")]
        [TestCase("StatusLoss")]
        public void AuthoredShaderGraphDrawsVisibleGeometry(string name)
        {
            const int size = 256;
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32);
            var image = new Texture2D(size, size, TextureFormat.RGB24, false);
            var root = new GameObject("Graph test");
            var camera = root.AddComponent<Camera>();
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/VFX/Effects/Presentation/" + name + ".prefab");
                var instance = Object.Instantiate(prefab, root.transform, false);
                foreach (var node in instance.GetComponentsInChildren<Transform>()) node.gameObject.layer = 31;
                instance.transform.localPosition = Vector3.forward * 10;
                instance.transform.localRotation = Quaternion.identity;
                var shader = instance.GetComponent<Renderer>().sharedMaterial.shader;
                Assert.That(AssetDatabase.GetAssetPath(shader), Does.EndWith(".shadergraph"));
                var particle = instance.GetComponentInChildren<ParticleSystem>();
                if (particle)
                {
                    particle.Simulate(particle.main.loop ? 1 : .15f, false, true, false);
                    Assert.That(particle.particleCount, Is.Positive);
                }
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = Mathf.Abs(instance.transform.localScale.x) * .55f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.cullingMask = 1 << 31;
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                Directory.CreateDirectory("Logs/Effects");
                File.WriteAllBytes("Logs/Effects/" + name + ".png", image.EncodeToPNG());
                Assert.False(ShaderUtil.ShaderHasError(shader), shader.name);
                var pixels = image.GetPixels32();
                Assert.That(pixels.Count(p => p.r > 15 || p.g > 15 || p.b > 15), Is.InRange(128, size * size * 3 / 4));
            }
            finally
            {
                camera.targetTexture = null;
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                RenderTexture.active = previous;
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(image);
                RenderTexture.ReleaseTemporary(target);
            }
        }
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.Editor;
using FFOne.Tutorial;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEngine;
using UnityEngine.TestTools;
using Object=UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class NativeEffectPublicationTests
    {
        [Test]
        public void PublishedDefinitionsOwnPersistentSharedResourcesAndCellsDoNotCarryPayloads()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var effects = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/VFX" })
                .Select(guid => AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid)))
                .Select(root => root.GetComponent<TutorialEffectPlayback>())
                .Where(effect => effect).ToArray();
            // Canonical effects, projectiles, combat results and vehicle effects.
            Assert.AreEqual(319 + 45 + 20 + 3, effects.Length);
            Assert.That(effects.Select(effect => effect.Address), Is.Unique);
            foreach (var name in new[] { "WorldCombatEffects", "WorldNanoEffectLibrary" })
            {
                var library = Resources.Load<WorldNanoEffectLibrary>(name);
                Assert.That(library.Effects, Is.Not.Empty);
                Assert.That(library.Effects, Is.SubsetOf(effects), name);
            }
            foreach (var definition in effects)
            {
                string path = AssetDatabase.GetAssetPath(definition.gameObject);
                string guid = AssetDatabase.AssetPathToGUID(path);
                Assert.That(path, Does.EndWith(".prefab"));
                Assert.False(File.Exists(Path.ChangeExtension(path, ".asset")), path);
                Assert.That(definition.GetComponentsInChildren<TutorialEffectPlayback>(true), Has.Length.EqualTo(1), path);
                Assert.That(settings.FindAssetEntry(guid)?.address, Is.EqualTo(definition.Address), definition.name);
                Assert.That(definition.SourceHash,Is.Not.Empty,definition.name);
                if (definition.Model) AssertNestedSource(definition, definition.Model.transform);
                if (definition.Accent) AssertNestedSource(definition, definition.Accent);
                if (definition.WeaponTrail) AssertNestedSource(definition, definition.WeaponTrail);
                // ES100 is the source's intentional non-rendering projectile.
                if (definition.Id != 100)
                    Assert.That(definition.Model || definition.Emitters.Length > 0 ||
                        definition.ElementParticles.Length > 0 || definition.TrailLength > 0,
                        Is.True, definition.name);
                foreach (var emitter in definition.Emitters)
                {
                    Assert.That(emitter.Keys, Is.Not.Empty, definition.name);
                    var source = AssertNestedSource(definition, emitter.System);
                    AssertParticlePrefab(source, emitter.Id);
                    if (emitter.Billboard) AssertNestedSource(definition, emitter.Billboard);
                    if (emitter.TutorialMaterial) AssertParticleMaterial(emitter.TutorialMaterial, emitter.Id);
                }
                foreach (var element in definition.ElementParticles)
                {
                    Assert.True(element, definition.name);
                    Assert.That(element.Keys, Is.Not.Empty, definition.name);
                    AssertParticlePrefab(element.Prefab, element.Id);
                }
                foreach(var material in new[]{definition.WorldTrailMaterial,definition.TutorialTrailMaterial}.Where(m=>m))
                {Assert.True(AssetDatabase.Contains(material));Assert.True(material.IsKeywordEnabled(NativeWoundTrail.Keyword));}
            }
            // Scene traversal may unload unused prefabs between batches. Compare persistent identities.
            var effectIds = effects.Select(effect => GlobalObjectId.GetGlobalObjectIdSlow(effect)).ToHashSet();
            var particleIds = new HashSet<GlobalObjectId>();
            int elements = 0;
            EnvironmentCellBinding.ReadAll(scene =>
            {
                foreach (var root in scene.GetRootGameObjects()) AssertNoPayload(root);
                foreach (var effect in scene.GetComponentsInChildren<WorldSceneEffect>(true))
                {
                    AssertNoPayload(effect);
                    foreach (var element in effect.Elements)
                    {
                        Assert.True(element.Definition && effectIds.Contains(GlobalObjectId.GetGlobalObjectIdSlow(element.Definition)),
                            scene.name + " " + effect.name);
                        elements++;
                    }
                    foreach (var particle in effect.Particles)
                    {
                        var definition = particle.Definition;
                        Assert.True(definition && AssetDatabase.Contains(definition), scene.name + " " + effect.name);
                        Assert.That(particle.Keys, Is.Not.Empty, definition.Id);
                        if (particleIds.Add(GlobalObjectId.GetGlobalObjectIdSlow(definition)))
                            AssertParticlePrefab(definition.Prefab, definition.Id);
                    }
                }
            });
            Assert.That(particleIds, Is.Not.Empty);
            Assert.Greater(elements, 0);
        }

        static void AssertNoPayload(UnityEngine.Object component)
        {
            string data = EditorJsonUtility.ToJson(component);
            Assert.That(data, Does.Not.Contain("effectPrefabClosures"), component.name);
            Assert.That(data, Does.Not.Contain("base64"), component.name);
        }

        static T AssertNestedSource<T>(TutorialEffectPlayback effect, T child) where T : Component
        {
            Assert.True(child, effect.name);
            Assert.That(child.transform, Is.Not.SameAs(effect.transform), effect.name);
            Assert.True(child.transform.IsChildOf(effect.transform), effect.name);
            var source = PrefabUtility.GetCorrespondingObjectFromSource(child);
            Assert.True(source && PrefabUtility.IsPartOfPrefabAsset(source), effect.name + "/" + child.name);
            return source;
        }

        static void AssertParticlePrefab(ParticleSystem prefab, string id)
        {
            Assert.That(id, Is.Not.Empty);
            Assert.True(prefab, id);
            Assert.True(AssetDatabase.Contains(prefab) && PrefabUtility.IsPartOfPrefabAsset(prefab), id);
            string guid = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(prefab));
            Assert.That(AddressableAssetSettingsDefaultObject.Settings.FindAssetEntry(guid)?.address,
                Is.EqualTo("ffone/" + guid), id);
            var emission = prefab.emission;
            Assert.True(emission.enabled, id);
            Assert.That(emission.burstCount, Is.EqualTo(1), id);
            Assert.That(emission.GetBurst(0).count.constant, Is.Positive, id);
            Assert.That(prefab.main.startLifetime.constant, Is.Positive, id);
            Assert.That(prefab.main.startSize.constant, Is.Positive, id);
            if (prefab.sizeOverLifetime.enabled && prefab.sizeOverLifetime.separateAxes)
                Assert.True(prefab.main.startSize3D, id);
            Assert.True(prefab.colorOverLifetime.enabled, id);
            Assert.That(prefab.colorOverLifetime.color.mode, Is.EqualTo(ParticleSystemGradientMode.Gradient), id);
            var renderer = prefab.GetComponent<ParticleSystemRenderer>();
            Assert.True(renderer, id);
            AssertParticleMaterial(renderer.sharedMaterial, id);
        }

        [Test]
        public void ParticlePrefabsEmitTheirFirstBurstWithoutAPlaybackController()
        {
            var prefabs = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets/VFX" })
                .Select(guid => AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid))
                    .GetComponent<ParticleSystem>())
                .Where(system => system).ToArray();
            Assert.That(prefabs, Is.Not.Empty);
            foreach (var prefab in prefabs)
            {
                var instance = Object.Instantiate(prefab);
                try
                {
                    instance.Simulate(.01f, false, true, false);
                    Assert.That(instance.particleCount, Is.EqualTo((int)prefab.emission.GetBurst(0).count.constant), prefab.name);
                }
                finally { Object.DestroyImmediate(instance.gameObject); }
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void MegaAttackProjectileUsesItsTwoNestedEmittersAndOneAccentWithoutDuplicates(bool spawnedByGame)
        {
            const string path = "Assets/VFX/CombatResults/ES18_megaattack_projectile_01/ES18_megaattack_projectile_01.prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            Assert.True(prefab, path);
            Assert.False(File.Exists(Path.ChangeExtension(path, ".asset")));
            var effect = prefab.GetComponent<TutorialEffectPlayback>();
            Assert.True(effect);
            Assert.That(effect.Id, Is.EqualTo(18));
            Assert.That(effect.Address, Is.EqualTo(EffectPrefabs.Resource(18)));
            using var assets = TutorialEffectAssets.Load(18, null, worldShader: true);
            Assert.That(assets.Definition, Is.SameAs(effect));

            ParticleSystem[] BoundSystems(TutorialEffectPlayback playback)
            {
                Assert.That(playback.Emitters, Has.Length.EqualTo(2));
                Assert.That(playback.Accent, Is.TypeOf<ParticleSystemRenderer>());
                var systems = playback.Emitters.Select(binding => binding.System)
                    .Append(playback.Accent.GetComponent<ParticleSystem>()).ToArray();
                Assert.That(systems, Is.Unique);
                Assert.That(playback.GetComponentsInChildren<ParticleSystem>(true), Is.EquivalentTo(systems));
                return systems;
            }

            BoundSystems(effect);
            var root = new GameObject("Mega attack fixture");
            try
            {
                var playback = spawnedByGame ? assets.Instantiate(root.transform) :
                    Object.Instantiate(prefab, root.transform).GetComponent<TutorialEffectPlayback>();
                var children = BoundSystems(playback);
                if (spawnedByGame) playback.Initialize(assets, 1, null);
                // In play mode Start also runs on instances already initialized by the spawner.
                typeof(TutorialEffectPlayback).GetMethod("Start", System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic).Invoke(playback, null);
                Assert.That(BoundSystems(playback), Is.EqualTo(children));
                Assert.That(root.GetComponentsInChildren<ParticleSystem>(true), Is.EquivalentTo(children));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [UnityTest]
        public IEnumerator MegaAttackProjectileEmitsFromBothLayersInPlayMode()
        {
            yield return new EnterPlayMode();
            var parent = new GameObject("Attack test");
            try
            {
                var prefab = WorldCombatEffects.Find(18);
                Assert.True(prefab);
                var sceneEffect = Object.Instantiate(prefab, parent.transform);
                var shot = NativeCombatEffect.Spawn(parent.transform, prefab, null, Vector3.right, 2);
                yield return null;
                yield return null;
                foreach (var playback in new[] { sceneEffect, shot.GetComponent<TutorialEffectPlayback>() })
                {
                    Assert.That(playback.GetComponentsInChildren<ParticleSystem>(true), Has.Length.EqualTo(3));
                    for (int i = 0; i < 2; i++)
                    {
                        var system = playback.Emitters[i].System;
                        Assert.True(system.isPlaying, system.name);
                        Assert.That(system.particleCount, Is.Positive, system.name);
                        var size = prefab.Emitters[i].System.main.startSizeMultiplier;
                        Assert.That(system.main.startSizeMultiplier, Is.EqualTo(size * (playback == sceneEffect ? 1 : 2)));
                    }
                }
            }
            finally { Object.Destroy(parent); }
            yield return new ExitPlayMode();
        }

        [Test]
        public void RapidProjectileKeepsItsTwentyMillisecondBurstInterval()
        {
            var effect = EffectPrefabs.Load(EffectPrefabs.Resource(18));
            var system = Object.Instantiate(effect.Emitters[0].System);
            try
            {
                system.Simulate(.01f, false, true, false);
                Assert.That(system.particleCount, Is.EqualTo(1));
                for (int i = 0; i < 4; i++) system.Simulate(.02f, false, false, false);
                Assert.That(system.particleCount, Is.EqualTo(5));
            }
            finally { Object.DestroyImmediate(system.gameObject); }
        }

        static void AssertParticleMaterial(Material material, string id)
        {
            Assert.True(material, id);
            Assert.True(AssetDatabase.Contains(material), id);
            Assert.True(material.mainTexture, AssetDatabase.GetAssetPath(material));
            Assert.True(AssetDatabase.Contains(material.mainTexture), id);
        }

        [TestCase(849, 4)]
        [TestCase(850, 3)]
        public void BasketballSplatsEmitOneParticlePerLayerWithoutRepeating(int id, int layers)
        {
            var definition = EffectPrefabs.Load(EffectPrefabs.Resource(id));
            Assert.True(definition);
            Assert.That(definition.Emitters, Has.Length.EqualTo(layers));
            foreach (var emitter in definition.Emitters)
            {
                var prefab = emitter.System;
                Assert.True(prefab, emitter.Id);
                Assert.False(prefab.main.loop, emitter.Id);
                Assert.True(prefab.sizeOverLifetime.enabled && prefab.sizeOverLifetime.separateAxes, emitter.Id);
                var emission = prefab.emission;
                Assert.True(emission.enabled, emitter.Id);
                Assert.That(emission.rateOverTime.constant, Is.Zero, emitter.Id);
                Assert.That(emission.rateOverDistance.constant, Is.Zero, emitter.Id);
                Assert.That(emission.burstCount, Is.EqualTo(1), emitter.Id);
                var burst = emission.GetBurst(0);
                Assert.That(burst.time, Is.Zero, emitter.Id);
                Assert.That(burst.cycleCount, Is.EqualTo(1), emitter.Id);
                Assert.That(burst.probability, Is.EqualTo(1), emitter.Id);
                Assert.That(burst.count.constant, Is.EqualTo(1), emitter.Id);
            }
        }

        [TestCase(425)]
        [TestCase(542)]
        [TestCase(690)]
        [TestCase(737)]
        [TestCase(739)]
        [TestCase(741)]
        [TestCase(777)]
        public void AuthoredEffectMeshesAreBoundToPublishedPrefabs(int id)
        {
            var definition = EffectPrefabs.Load(EffectPrefabs.Resource(id));
            Assert.That(definition, Is.Not.Null);
            Assert.That(definition.Model, Is.Not.Null, definition.name);
            var renderers = definition.Model.GetComponentsInChildren<MeshRenderer>(true);
            Assert.That(renderers, Is.Not.Empty);
            foreach (var renderer in renderers)
            {
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(mesh, Is.Not.Null, renderer.name);
                Assert.That(mesh.vertexCount, Is.Positive);
                Assert.That(mesh.GetIndexCount(0), Is.Positive);
                Assert.That(renderer.sharedMaterial, Is.Not.Null);
                Assert.That(renderer.sharedMaterial.mainTexture, Is.Not.Null);
                if (renderer.sharedMaterial.GetFloat("_VertexColorAD") > .5f)
                    Assert.That(mesh.colors32.Length, Is.EqualTo(mesh.vertexCount), renderer.name);
            }
            if (id == 777)
            {
                Assert.That(renderers.Length, Is.EqualTo(11));
                Assert.That(definition.Emitters.Length, Is.EqualTo(4));
            }
        }

        [TestCase("Assets/Rendering/Shaders/WorldParticle.shader")]
        [TestCase("Assets/Rendering/Shaders/TutorialParticle.shader")]
        public void ParticleShaderCompilesWithSharedTrailCode(string path)
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            Assert.That(shader, Is.Not.Null, path);
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, path);
        }

        [TestCase(15,true)] [TestCase(391,true)] [TestCase(366,false)] [TestCase(668,false)] [TestCase(740,false)]
        [TestCase(743, true)] [TestCase(800, false)]
        public void PublishedPixelPayloadsMatchAcceptedTextureData(int id,bool projectile)
        {
            var definition = EffectPrefabs.Load(EffectPrefabs.Resource(id, projectile));
            Assert.True(definition);
            bool idle = id is 743 or 800;
            string identity = (projectile ? "map/shared/projectiles/effects/es" : "map/shared/effects/es") + id + ".closure";
            var data = idle
                ? JObject.Parse(File.ReadAllText("Tools/SourceData/" + identity + ".json"))
                : NativeData.Load(identity).ToToken();
            var objects=(JArray)data["objects"];int index=0;
            foreach(var entry in objects.Where(o=>(string)o["objectType"]=="MonoBehaviour"&&o["value"]?["numberPerGeneration"]!=null))
            {
                var settings=entry["value"];long actor=(long)settings["m_GameObject"]["pathId"];bool trail=(int)settings["m_iGenType"]==12;
                var renderer=objects.Single(o=>(string)o["objectType"]==(trail?"MeshRenderer":"ParticleRenderer")&&(long?)o["value"]?["m_GameObject"]?["pathId"]==actor)["value"];
                var source=objects.Single(o=>(string)o["objectType"]=="Material"&&(long)o["pathId"]==(long)renderer["m_Materials"][0]["pathId"])["value"];
                var env=source["m_SavedProperties"]["m_TexEnvs"].Single(v=>(string)v[0]["name"]=="_MainTex")[1];
                var t=objects.Single(o=>(string)o["objectType"]=="Texture2D"&&(long)o["pathId"]==(long)env["m_Texture"]["pathId"])["value"];
                int f=(int)t["m_TextureFormat"];var format=f switch{10=>TextureFormat.DXT1,12=>TextureFormat.DXT5,2=>TextureFormat.ARGB4444,3=>TextureFormat.RGB24,4=>TextureFormat.RGBA32,_=>throw new Exception("Unknown source texture")};
                var original=new Texture2D((int)t["m_Width"],(int)t["m_Height"],format,(bool)t["m_MipMap"],false){filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Repeat};
                try
                {
                    original.LoadRawTextureData(Convert.FromBase64String((string)t["image data"]["base64"]));original.Apply(false,true);
                    var material = trail ? definition.TutorialTrailMaterial :
                        idle ? definition.Emitters[index++].WorldMaterial : definition.Emitters[index++].TutorialMaterial;
                    Assert.True(material);var published=(Texture2D)material.mainTexture;
                    Assert.AreEqual(original.width,published.width);Assert.AreEqual(original.height,published.height);Assert.AreEqual(original.format,published.format);Assert.AreEqual(original.mipmapCount,published.mipmapCount);
                    var rt=RenderTexture.GetTemporary(original.width,original.height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                    var read=new Texture2D(original.width,original.height,TextureFormat.RGBA32,false,true);var previous=RenderTexture.active;
                    try
                    {
                        Color32[] Pixels(Texture texture){Graphics.Blit(texture,rt);RenderTexture.active=rt;read.ReadPixels(new Rect(0,0,read.width,read.height),0,0);read.Apply();return read.GetPixels32();}
                        Assert.That(Pixels(published),Is.EqualTo(Pixels(original)),"Published pixel data ES"+id);
                    }
                    finally{RenderTexture.active=previous;RenderTexture.ReleaseTemporary(rt);Object.DestroyImmediate(read);}
                }
                finally{Object.DestroyImmediate(original);}
            }
        }
        [Test]
        public void RepeatedEffectSpawnsShareTexturesButIsolateTrailState()
        {
            using var first=TutorialEffectAssets.Load(15,null,true,true);
            using var second=TutorialEffectAssets.Load(15,null,true,true);
            Assert.That(first.Definition,Is.SameAs(second.Definition));Assert.That(first.TrailMaterial,Is.SameAs(second.TrailMaterial));
            var root=new GameObject("Shared effect fixture");
            try
            {
                for (int i = 0; i < 8; i++)
                {
                    var assets = i % 2 == 0 ? first : second;
                    assets.Instantiate(root.transform).Initialize(assets, 1, null);
                }
                var trails = root.GetComponentsInChildren<LineRenderer>();
                Assert.That(trails.Length, Is.EqualTo(8));
                Assert.That(trails.Select(trail => trail.sharedMaterial), Is.Unique);
                foreach (var trail in trails)
                {
                    Assert.That(trail.sharedMaterial, Is.Not.SameAs(first.TrailMaterial));
                    Assert.That(trail.sharedMaterial.mainTexture, Is.SameAs(first.TrailMaterial.mainTexture));
                }
            }
            finally
            {
                foreach (var playback in root.GetComponentsInChildren<TutorialEffectPlayback>(true))
                    typeof(TutorialEffectPlayback).GetMethod("OnDestroy", System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.NonPublic).Invoke(playback, null);
                Object.DestroyImmediate(root);
            }
            Assert.True(first.TrailMaterial);Assert.True(first.TrailMaterial.mainTexture);
        }
    }
}

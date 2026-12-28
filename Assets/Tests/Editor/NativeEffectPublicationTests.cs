using System;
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
using Object=UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class NativeEffectPublicationTests
    {
        [Test]
        public void PublishedDefinitionsOwnPersistentSharedResourcesAndCellsDoNotCarryPayloads()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var effects=AssetDatabase.FindAssets("t:NativeEffectDefinition",new[]{"Assets/VFX"});
            // Canonical effects, projectiles, combat results and vehicle effects.
            Assert.AreEqual(319 + 33 + 20 + 3, effects.Length);
            foreach(var guid in effects)
            {
                var definition=AssetDatabase.LoadAssetAtPath<NativeEffectDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                Assert.That(settings.FindAssetEntry(guid)?.address, Is.EqualTo(definition.Address), definition.name);
                Assert.That(definition.SourceHash,Is.Not.Empty,definition.name);
                // ES100 is the source's intentional non-rendering projectile.
                if (definition.Id != 100)
                    Assert.That(definition.Model || definition.Emitters.Length > 0 ||
                        definition.ElementParticles.Length > 0 || definition.TrailLength > 0,
                        Is.True, definition.name);
                foreach(var plan in definition.Emitters)
                {
                    Assert.That(plan.Keys,Is.Not.Empty,definition.name);
                    foreach(var material in new[]{plan.WorldMaterial,plan.TutorialMaterial}.Where(m=>m))
                    {
                        Assert.That(AssetDatabase.Contains(material), Is.True, definition.name);
                        Assert.That(material.mainTexture, Is.Not.Null, AssetDatabase.GetAssetPath(material));
                        Assert.That(AssetDatabase.Contains(material.mainTexture), Is.True, definition.name);
                    }
                }
                foreach(var material in new[]{definition.WorldTrailMaterial,definition.TutorialTrailMaterial}.Where(m=>m))
                {Assert.True(AssetDatabase.Contains(material));Assert.True(material.IsKeywordEnabled(NativeWoundTrail.Keyword));}
            }
            foreach(var guid in AssetDatabase.FindAssets("t:WorldCellDefinition", new[] { EnvironmentWorldWorkspace.TilesRoot }))
            {
                var cell=AssetDatabase.LoadAssetAtPath<WorldCellDefinition>(AssetDatabase.GUIDToAssetPath(guid));
                Assert.True(cell.Effects,cell.TileId);Assert.True(AssetDatabase.Contains(cell.Effects));
                var data=JObject.Parse(cell.Effects.Behaviour);
                Assert.Null(data["effectPrefabClosures"],cell.TileId);
                Assert.That(cell.Effects.Behaviour,Does.Not.Contain("\"base64\""),cell.TileId);
                foreach(var plan in cell.Effects.Particles){Assert.True(plan);Assert.True(AssetDatabase.Contains(plan.Settings.WorldMaterial.mainTexture));}
            }
        }

        [TestCase(425)]
        [TestCase(542)]
        [TestCase(690)]
        [TestCase(737)]
        [TestCase(777)]
        public void AuthoredEffectMeshesAreBoundToPublishedPrefabs(int id)
        {
            var definition = ContentAssets.Load<NativeEffectDefinition>(NativeEffectDefinition.Resource(id));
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
            var definition=ContentAssets.Load<NativeEffectDefinition>(NativeEffectDefinition.Resource(id,projectile));Assert.True(definition);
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
                for(int i=0;i<8;i++)root.AddComponent<TutorialEffectPlayback>().Initialize(i%2==0?first:second,1,null);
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
                foreach(var playback in root.GetComponents<TutorialEffectPlayback>())typeof(TutorialEffectPlayback).GetMethod("OnDestroy",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(playback,null);
                Object.DestroyImmediate(root);
            }
            Assert.True(first.TrailMaterial);Assert.True(first.TrailMaterial.mainTexture);
        }
    }
}

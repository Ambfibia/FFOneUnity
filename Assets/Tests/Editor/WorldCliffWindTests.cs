using FFOne.Editor;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldCliffWindTests
    {
        [Test]
        public void GustsKeepTheirSpreadAndAlwaysAdvanceDownwind()
        {
            var wind = Quaternion.Euler(0, 47.5f, 0) * Vector3.forward;
            for (int i = 0; i <= 20; i++)
            {
                var gust = new WorldCliffWind.Gust(Vector3.zero, i / 20f);
                var start = gust.Point(0);
                var course = gust.Point(1) - start;
                float angle = Vector3.SignedAngle(wind, course, Vector3.up);
                Assert.That(angle, Is.EqualTo(-22.5f + 45 * i / 20f).Within(.01f));
                for (int step = 1; step <= 32; step++)
                {
                    var end = gust.Point(step / 32f);
                    Assert.Greater(Vector3.Dot(end - start, wind), 0);
                    start = end;
                }
            }
        }

        [Test]
        public void ClientWindUsesTheWorldParticleShaderAndQuietFilteredAmbience()
        {
            var scene = EditorSceneManager.OpenPreviewScene(FrontendProject.ScenePath);
            try
            {
                var effect = scene.GetComponentInChildren<WorldStreamer>(true).GetComponent<WorldCliffWind>();
                Assert.True(effect && effect.enabled);
                Assert.AreEqual("FFOne/WorldParticle", effect.ribbon.shader.name);
                Assert.Greater(effect.ribbon.renderQueue, 3002, "Draw after the water surface");
                Assert.AreEqual("ambience_cliff_wind", effect.wind.name);
                Assert.AreEqual(AudioClipLoadType.Streaming, effect.wind.loadType);
                using var settings = new SerializedObject(effect);
                Assert.That(settings.FindProperty("volume").floatValue, Is.InRange(.01f, .25f));
                Assert.That(settings.FindProperty("cutoff").floatValue, Is.InRange(500, 3000));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void OnlyExposedDeepDropsInTheFutureEmitWind()
        {
            var root = new GameObject("Cliff");
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(150, 1, 150) };
            var anchor = new Vector3(6221, -57, 1474);
            var stream = root.AddComponent<WorldStreamer>();
            var wind = root.AddComponent<WorldCliffWind>();
            try
            {
                stream.View = root.AddComponent<Camera>();
                stream.View.enabled = false;
                stream.Anchor = anchor;
                wind.ribbon = AssetDatabase.LoadAssetAtPath<Material>("Assets/Rendering/Effects/CliffWind.mat");
                LifecycleTest.Invoke(wind, "Awake");
                var renderer = root.GetComponentInChildren<MeshRenderer>();
                var source = root.GetComponentInChildren<AudioSource>();
                Assert.AreEqual("Ambience", source.outputAudioMixerGroup.name);
                Assert.True(source.loop && !source.playOnAwake && source.GetComponent<AudioLowPassFilter>());
                using var cell = new GroundingTestCell();
                cell.AddTerrain(data, anchor - new Vector3(75, 55, 75));
                var water = GameObject.CreatePrimitive(PrimitiveType.Plane);
                cell.AddRoot(water);
                water.layer = SurfaceInfection.WaterLayer;
                water.transform.position = anchor - Vector3.up * 43;
                water.transform.localScale = Vector3.one * 15;
                var bridge = new GameObject("Bridge").AddComponent<BoxCollider>();
                cell.AddRoot(bridge.gameObject);
                bridge.size = new Vector3(150, 1, 150);
                bridge.transform.position = anchor - Vector3.up * 3;
                cell.Present(stream);

                bool VisibleAt(Vector3 position)
                {
                    stream.Anchor = position;
                    Physics.SyncTransforms();
                    LifecycleTest.Invoke(wind, "LateUpdate");
                    return renderer.enabled;
                }

                Assert.False(VisibleAt(anchor), "Solid bridge covers the water");
                bridge.enabled = false;
                Assert.True(VisibleAt(anchor + Vector3.right * 5));
                var mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(mesh.vertexCount, Is.GreaterThan(0));
                Assert.Less(mesh.bounds.max.y, anchor.y);
                Assert.Greater(mesh.bounds.min.y, water.transform.position.y);
                water.layer = SurfaceInfection.FusionMatterLayer;
                Assert.True(VisibleAt(anchor));
                stream.ApplyGraphics(new JObject { ["particles"] = 1 });
                Assert.False(VisibleAt(anchor));
                stream.ApplyGraphics(new JObject { ["particles"] = 2 });
                Assert.True(VisibleAt(anchor));
                Assert.False(VisibleAt(anchor + Vector3.right * 150), "Leaving the edge");
                Assert.True(VisibleAt(anchor));
                LifecycleTest.Invoke(wind, "OnDisable");
                Assert.False(renderer.enabled);
                Assert.True(VisibleAt(anchor));
                Assert.That(root.GetComponentsInChildren<AudioSource>(), Has.Length.EqualTo(1));
                stream.Tutorial = true;
                Assert.False(VisibleAt(anchor));
                stream.Tutorial = false;
                stream.MapNumber = 1;
                Assert.False(VisibleAt(anchor));
                stream.MapNumber = 0;
                Assert.False(VisibleAt(water.transform.position + Vector3.up * 5), "Shallow bank");
                water.transform.position = new Vector3(anchor.x, -70, anchor.z);
                Assert.False(VisibleAt(anchor + Vector3.up * 20), "Inland pool seen from a roof");
                water.SetActive(false);
                Assert.False(VisibleAt(anchor), "Bare ground");
            }
            finally
            {
                LifecycleTest.Invoke(wind, "OnDestroy");
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(data);
            }
        }
    }
}

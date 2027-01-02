using System.Collections;
using System.IO;
using System.Linq;
using FFOne.World;
using FFOne.Editor;
using UnityEngine.SceneManagement;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.VFX;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class WorldAmbientEffectsTests
    {
        static VisualEffectAsset Graph(string name) =>
            AssetDatabase.LoadAssetAtPath<VisualEffectAsset>($"Assets/Rendering/Effects/{name}.vfx");

        [Test]
        public void PublishedWorldUsesTheTwoGraphsAndOnlyTheLeafFallTiles()
        {
            var leaves = AssetDatabase.GetAssetPath(Graph("WindLeaves"));
            var spores = AssetDatabase.GetAssetPath(Graph("InfectedSpores"));
            var leavesTiles = new System.Collections.Generic.List<string>();
            var poison = Content.ContentAssets.Load<Texture2D>(SurfaceInfection.PoisonTexture);
            int sporeTiles = 0;
            foreach (var tile in WorldTileReference.All())
            {
                var dependencies = AssetDatabase.GetDependencies(EnvironmentWorldWorkspace.ScenePath(tile.Id), false);
                if (dependencies.Contains(leaves)) leavesTiles.Add(tile.Id);
                if (dependencies.Contains(spores))
                {
                    var data = dependencies.Where(path => path.Contains("/Terrain/") && path.EndsWith(".asset"))
                        .Select(AssetDatabase.LoadAssetAtPath<TerrainData>).Single(asset => asset);
                    Assert.True(data.terrainLayers.Any(layer => layer.diffuseTexture == poison), tile.Id);
                    sporeTiles++;
                }
            }
            Assert.AreEqual(82, sporeTiles);
            CollectionAssert.AreEquivalent(new[] { "map_09_09", "map_09_10", "map_10_09", "map_10_10", "map_11_07" }, leavesTiles);
        }

        [Test]
        public void FirstPoisonLayerAddsOneSceneEmitterAndSurvivesSave()
        {
            const string id = "map_98_96";
            string folder = EnvironmentWorldWorkspace.Folder(id);
            string path = EnvironmentWorldWorkspace.ScenePath(id);
            Assert.False(Directory.Exists(folder) || File.Exists(folder + ".meta"));
            Scene scene = default;
            try
            {
                EnvironmentWorldWorkspace.EnsureFolder(folder);
                File.Copy("Tools/Validation/Fixtures/AuthoredCell.unity", path);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                var data = new TerrainData { heightmapResolution = 33, alphamapResolution = 32 };
                AssetDatabase.CreateAsset(data, folder + "/Terrain.asset");
                var terrain = Terrain.CreateTerrainGameObject(data);
                SceneManager.MoveGameObjectToScene(terrain, scene);
                Assert.True(EditorSceneManager.SaveScene(scene, path));
                Assert.IsEmpty(scene.GetComponentsInChildren<WorldAmbientEffect>(true));
                data.terrainLayers = new[] { AssetDatabase.LoadAssetAtPath<TerrainLayer>(
                    "Assets/Environment/Terrain/Layers/PoisonTile_02_16x16.terrainlayer") };
                for (int i = 0; i < 2; i++)
                    data.DirtyTextureRegion(TerrainData.AlphamapTextureName, new RectInt(i, 0, 1, 1), false);
                Assert.That(scene.GetComponentsInChildren<WorldAmbientEffect>(true), Has.Length.EqualTo(1));
                Assert.True(EditorSceneManager.SaveScene(scene, path));
                Assert.True(EditorSceneManager.CloseScene(scene, true));
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                var emitter = scene.GetComponentsInChildren<WorldAmbientEffect>(true).Single();
                Assert.IsNull(emitter.transform.parent);
                Assert.AreEqual(Graph("InfectedSpores"), emitter.GetComponent<VisualEffect>().visualEffectAsset);
                using var settings = new SerializedObject(emitter);
                Assert.True(settings.FindProperty("requireInfection").boolValue);
            }
            finally
            {
                if (scene.IsValid() && scene.isLoaded) EditorSceneManager.CloseScene(scene, true);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void SporesRequireAContinuousAreaButOneCellStillCausesPoisonContact()
        {
            var position = new Vector3(9 * 512 + 50, 0, 10 * 512 + 110);
            var data = new TerrainData { heightmapResolution = 33, alphamapResolution = 256, size = new Vector3(512, 1, 512) };
            var clean = new TerrainLayer();
            var poison = AssetDatabase.LoadAssetAtPath<TerrainLayer>("Assets/Environment/Terrain/Layers/PoisonTile_02_8x8.terrainlayer");
            var second = AssetDatabase.LoadAssetAtPath<TerrainLayer>("Assets/Environment/Terrain/Layers/PoisonTile_02_4x4.terrainlayer");
            data.terrainLayers = new[] { clean, poison, second };
            var owner = Terrain.CreateTerrainGameObject(data);
            owner.transform.position = new Vector3(9 * 512, 0, 10 * 512);
            try
            {
                var surface = new SurfaceInfection(owner.GetComponent<Terrain>(), owner.GetComponent<TerrainCollider>());
                void Paint(int dx, int dz, float weight)
                {
                    data.SetAlphamaps(25 + dx, 55 + dz, new[,,] { { { 1 - weight, weight / 2, weight / 2 } } });
                }
                Paint(0, 0, .2f);
                Assert.False(surface.Painted(position));
                Paint(0, 0, .3f);
                Assert.True(surface.Painted(position));
                Assert.False(WorldAmbientEffect.LargeInfectedArea(surface, position));
                for (int z = -4; z <= 4; z += 2)
                    for (int x = -4; x <= 4; x += 2) Paint(x, z, 1);
                Assert.True(WorldAmbientEffect.LargeInfectedArea(surface, position));
                foreach (var offset in new[] { (0, 0), (2, 0), (-4, 0), (0, -2), (0, 4) })
                {
                    Paint(offset.Item1, offset.Item2, 0);
                    Assert.False(WorldAmbientEffect.LargeInfectedArea(surface, position));
                    Paint(offset.Item1, offset.Item2, 1);
                }
                Assert.False(WorldAmbientEffect.LargeInfectedArea(surface, position + Vector3.right * 512));
                Assert.False(WorldAmbientEffect.LargeInfectedArea(null, position));

                var pool = GameObject.CreatePrimitive(PrimitiveType.Plane);
                pool.transform.SetParent(owner.transform, false);
                pool.transform.position = position + Vector3.up;
                pool.transform.localScale = Vector3.one * 3;
                pool.layer = LayerMask.NameToLayer("Water");
                surface.Include(pool.GetComponent<MeshCollider>());
                Physics.SyncTransforms();
                Assert.False(WorldAmbientEffect.LargeInfectedArea(surface, position), "Clean water covers the paint");
                Paint(0, 0, 0);
                pool.layer = LayerMask.NameToLayer("FusionMatter");
                Assert.True(WorldAmbientEffect.LargeInfectedArea(surface, position), "The liquid itself is infected");
                pool.transform.position = position + Vector3.down;
                Physics.SyncTransforms();
                Assert.False(WorldAmbientEffect.LargeInfectedArea(surface, position), "The dry bank covers the liquid");
            }
            finally
            {
                Object.DestroyImmediate(owner);
                Object.DestroyImmediate(data);
                Object.DestroyImmediate(clean);
            }
        }

        [UnityTest]
        public IEnumerator GraphsFollowThePlayerAndReuseTheirInstancesAcrossWarpsAndQualityChanges()
        {
            yield return new EnterPlayMode();
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();

            var owner = new GameObject("Streaming ambient effects");
            var wind = new WorldWind();
            try
            {
                var stream = owner.AddComponent<WorldStreamer>();
                var infected = new Vector3(5098, 10, 4886);
                stream.Anchor = infected;
                float deadline = Time.realtimeSinceStartup + 120;
                while (!stream.IsReady || stream.PendingTiles != 0)
                {
                    yield return null;
                    Assert.That(stream.LastError, Is.Null.Or.Empty);
                    Assert.Less(Time.realtimeSinceStartup, deadline);
                }
                yield return null;
                var scene = stream.PresentedScenes.Single(cell => WorldTileReference.SceneId(cell.name) == "map_09_09");
                var effects = scene.GetComponentsInChildren<VisualEffect>(true);
                Assert.That(effects, Has.Length.EqualTo(2));
                Assert.True(effects.All(effect => effect.GetComponent<WorldAmbientEffect>() && effect.transform.parent == null));
                var neighbour = stream.PresentedScenes.Single(cell => WorldTileReference.SceneId(cell.name) == "map_10_09")
                    .GetComponentsInChildren<VisualEffect>(true);
                Assert.That(neighbour, Is.Not.Empty);
                Assert.False(neighbour.Any(effect => effect.enabled));
                if (SystemInfo.supportsComputeShaders)
                {
                    var leaves = effects.Single(effect => effect.visualEffectAsset == Graph("WindLeaves"));
                    var spores = effects.Single(effect => effect.visualEffectAsset == Graph("InfectedSpores"));
                    Assert.True(leaves.enabled && spores.enabled);
                    Assert.AreEqual(infected, spores.transform.position);
                    float authoredRate = leaves.playRate;
                    float sporeRate = spores.playRate;
                    wind.Advance(0, .1f, 0, 4);
                    yield return null;
                    Assert.AreEqual(authoredRate * 2, leaves.playRate);
                    Assert.AreEqual(sporeRate * 2, spores.playRate);
                    wind.Advance(1, .1f, 0, 0);
                    yield return null;
                    Assert.False(leaves.pause, "Existing leaves must keep falling in a lull.");
                    Assert.Positive(leaves.playRate);
                    Assert.True(spores.enabled);
                    Assert.False(spores.pause, "Spores must keep rising and fading in a lull.");
                    Assert.AreEqual(sporeRate * .5f, spores.playRate);
                    Assert.Positive(spores.playRate);
                    wind.Stop();
                    yield return null;
                    Assert.AreEqual(authoredRate, leaves.playRate);
                    Assert.AreEqual(sporeRate, spores.playRate);
                    Assert.False(spores.pause);
                    stream.Anchor = new Vector3(4864, 10, 4864);
                    yield return null;
                    Assert.AreEqual(stream.Anchor, leaves.transform.position);
                    Assert.False(spores.enabled);
                    stream.Anchor = infected;
                    stream.ApplyGraphics(new JObject { ["particles"] = 1 });
                    yield return null;
                    Assert.False(effects.Any(effect => effect.enabled));
                    stream.ApplyGraphics(new JObject { ["particles"] = 3 });
                    yield return null;
                    Assert.True(effects.All(effect => effect.enabled));
                    Assert.AreEqual(infected, leaves.transform.position);
                    CollectionAssert.AreEquivalent(effects, scene.GetComponentsInChildren<VisualEffect>(true));
                    stream.Anchor = new Vector3(5154, 10, 4866);
                    yield return null;
                    Assert.False(effects.Any(effect => effect.enabled));
                    Assert.True(neighbour.Single(effect => effect.visualEffectAsset == Graph("WindLeaves")).enabled);
                    stream.MapNumber = 1;
                    yield return null;
                    Assert.False(neighbour.Any(effect => effect && effect.enabled));
                }
                else Assert.False(effects.Any(effect => effect.enabled));
            }
            finally
            {
                wind.Stop();
                Object.Destroy(owner);
            }
            yield return null;
            yield return new ExitPlayMode();
        }

        [UnityTest]
        public IEnumerator BothGraphsRenderVisibleParticlesAwayFromTheWorldOrigin()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("Visual Effect Graph requires compute shaders.");
            yield return new EnterPlayMode();
            yield return null;
            const int width = 768, height = 512;
            var origin = new Vector3(50, 0, 20);
            var camera = new GameObject("Ambient capture").AddComponent<Camera>();
            var target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32);
            var image = new Texture2D(width, height, TextureFormat.RGB24, false);
            var previous = RenderTexture.active;
            bool asynchronous = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                camera.orthographic = true;
                camera.orthographicSize = 6;
                camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.targetTexture = target;
                camera.transform.position = origin + new Vector3(0, 4, -18);
                Directory.CreateDirectory("Logs/Effects");
                foreach (var graph in new[] { Graph("WindLeaves"), Graph("InfectedSpores") })
                {
                    var root = new GameObject(graph.name) { layer = 31 };
                    root.transform.SetParent(camera.transform, false);
                    root.transform.position = origin;
                    var effect = root.AddComponent<VisualEffect>();
                    effect.visualEffectAsset = graph;
                    effect.resetSeedOnPlay = false;
                    effect.startSeed = 42;
                    effect.Reinit();
                    // Allow registration with the render pipeline and readback of GPU simulation.
                    for (int i = 0; i < 8; i++) yield return null;
                    effect.Simulate(1f / 60, 120);
                    for (int i = 0; i < 12; i++) yield return null;
                    camera.Render();
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    File.WriteAllBytes("Logs/Effects/" + graph.name + ".png", image.EncodeToPNG());
                    int pixels = image.GetPixels32().Count(p => p.r > 10 || p.g > 10 || p.b > 10);
                    Debug.Log($"{graph.name} drew {pixels} pixels with {effect.aliveParticleCount} particles.");
                    Assert.That(pixels, Is.InRange(64, width * height / 10), graph.name);
                    root.SetActive(false);
                }
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                ShaderUtil.allowAsyncCompilation = asynchronous;
                Object.Destroy(camera.gameObject);
                Object.Destroy(image);
                RenderTexture.ReleaseTemporary(target);
            }
            yield return new ExitPlayMode();
        }
    }
}

using System.Collections;
using System.Linq;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class WorldStreamingTests
    {
        [Test]
        public void WaterfallSprayAndFlowKeepVertexColourAndOpacity()
        {
            const string root = "Assets/Environment/Water/Waterfalls/Waterfall/";
            foreach (string part in new[] { "E01_F", "E02_F", "E05_F_Part01", "E05_F_Part02", "E06_F_Part01", "E06_F_Part02" })
            {
                var model = AssetDatabase.LoadAssetAtPath<GameObject>(root + "Models/Waterfall_" + part + ".glb");
                Assert.That(model, Is.Not.Null, part);
                var mesh = model.GetComponentInChildren<MeshFilter>(true).sharedMesh;
                const UnityEngine.Rendering.VertexAttribute colour = UnityEngine.Rendering.VertexAttribute.Color;
                Assert.That(mesh.GetVertexAttributeDimension(colour), Is.EqualTo(4), part);
            }
            foreach (string name in new[] { "E01F", "E02", "E02F" })
            {
                var material = AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/Waterfall_" + name + ".mat");
                Assert.That(material.GetFloat("_VertexColorAD"), Is.EqualTo(1), name);
            }
        }

        [Test]
        public void PastSkyUsesMatchingCloudEdges()
        {
            var sky = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Sky/Materials/PastSkybox.mat");
            Assert.That(sky, Is.Not.Null);
            // The source names the sides from outside the cube. Unity views them from inside.
            var faces = new[] { ("Front", "front"), ("Left", "right"), ("Back", "back"),
                ("Right", "left"), ("Up", "top"), ("Down", "bottom") };
            foreach (var (side, image) in faces)
            {
                string slot = "_" + side + "Tex";
                var texture = sky.GetTexture(slot);
                Assert.That(texture, Is.Not.Null, slot);
                Assert.That(texture.name, Is.EqualTo(image), slot);
                Assert.That(texture.wrapModeU, Is.EqualTo(TextureWrapMode.Clamp), slot);
                Assert.That(texture.wrapModeV, Is.EqualTo(TextureWrapMode.Clamp), slot);
                Assert.That(sky.GetTextureScale(slot), Is.EqualTo(side == "Up" ? -Vector2.one : Vector2.one), slot);
                Assert.That(sky.GetTextureOffset(slot), Is.EqualTo(side == "Up" ? Vector2.one : Vector2.zero), slot);
            }
        }

        [Test]
        public void EnergyFenceDrawsOnceAfterCutoutEdgesWithoutModifyingSource()
        {
            var source = AssetDatabase.LoadAssetAtPath<Material>(
                "Assets/Environment/Infrastructure/Fences/FenceEf_MTSM/Materials/FenceEf_MTSM_04.mat");
            var cell = new WorldMaterialState.CellTextures();
            try
            {
                var fence = cell.Filter(source);
                Assert.That(fence.renderQueue, Is.EqualTo(3011));
                Assert.That(fence.GetFloat("_LateDstBlend"), Is.EqualTo(1));
                Assert.That(fence.GetFloat("_ZWrite"), Is.Zero);
                Assert.That(fence.GetShaderPassEnabled("UniversalForwardOnly"), Is.False);
                Assert.That(fence.GetShaderPassEnabled("FFCharacterOutline"), Is.True);
                Assert.That(source.GetFloat("_LateDstBlend"), Is.EqualTo(10));
            }
            finally
            {
                cell.Release();
            }
        }

        [TestCase(0, 10, true, false)]
        [TestCase(1, 10, true, true)]
        [TestCase(0, 1, false, true)]
        [TestCase(1, 1, false, true)]
        public void WorldPassesMatchShaderDiscardRules(int cutout, int destination, bool forward, bool late)
        {
            var source = new Material(Shader.Find("FFOne/NativeWorld"));
            var cell = new WorldMaterialState.CellTextures();
            try
            {
                source.SetFloat("_DepthCutout", cutout);
                source.SetFloat("_LateDstBlend", destination);
                var prepared = cell.Filter(source);
                Assert.That(cell.Filter(source), Is.SameAs(prepared));
                Assert.That(prepared.GetShaderPassEnabled("UniversalForwardOnly"), Is.EqualTo(forward));
                Assert.That(prepared.GetShaderPassEnabled("FFCharacterOutline"), Is.EqualTo(late));
                Assert.That(source.GetShaderPassEnabled("UniversalForwardOnly"), Is.True);
                Assert.That(source.GetShaderPassEnabled("FFCharacterOutline"), Is.True);
            }
            finally
            {
                cell.Release();
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void DetachedCameraStreamsSceneryWhileMotorRetainsItsOwnBorder()
        {
            var owner = new GameObject("Detached camera coverage");
            try
            {
                var stream = owner.AddComponent<WorldStreamer>();
                var plan = new WorldTilePlan();
                stream.Anchor = new Vector3(3072, 0, 3072);
                var eye = new GameObject("Eye").transform;
                eye.SetParent(owner.transform);
                eye.position = new Vector3(11.5f, 0, 6.5f) * WorldTileReference.Size;
                stream.DetachedView = eye;
                plan.Refresh(stream, WorldStreamer.MaximumViewRadius);
                Assert.That(plan.MotorCells.Count, Is.EqualTo(4));
                Assert.That(plan.Required.Count, Is.LessThanOrEqualTo(WorldStreamer.MaximumRoots));
                Assert.True(plan.Contains(WorldTileReference.At(11, 6)));
                foreach (var target in plan.MotorCells) Assert.True(plan.Contains(target.Tile));
                stream.Anchor = eye.position;
                plan.Refresh(stream, WorldStreamer.MaximumViewRadius);
                Assert.That(plan.MotorCells.Count, Is.EqualTo(1));
                Assert.AreEqual(plan.Required.Count, plan.Required.Select(c => c.Tile.Id).Distinct().Count());
                stream.DetachedView = null;
                plan.Refresh(stream, WorldStreamer.MaximumViewRadius);
                Assert.AreSame(plan.Required, plan.MotorCells);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void CoordinateLookupMatchesEveryOverworldCellAcrossEdgesAndTeleports()
        {
            var owner = new GameObject("Coordinate streaming");
            try
            {
                var stream = owner.AddComponent<WorldStreamer>();
                var plan = new WorldTilePlan();
                var cells = WorldTileReference.All();
                Assert.AreEqual(170, cells.Length);
                var overworld = cells.Where(tile => tile.X >= 3 || tile.Z >= 3).ToArray();
                Assert.AreEqual(161, overworld.Length);
                var probes = cells.SelectMany(tile => new[] { tile.Minimum, tile.Maximum,
                    (tile.Minimum + tile.Maximum) * .5f, tile.Minimum - new Vector3(.01f, 0, .01f) })
                    .Concat(new[] { new Vector3(179, 0, 4050), new Vector3(-100000, 0, -100000), Vector3.zero });
                foreach (var position in probes)
                foreach (float radius in new[] { 356, 496, 510, 356 })
                {
                    stream.Anchor = position;
                    plan.Refresh(stream, radius);
                    var expected = overworld.Select(t => (t.Id, Distance: t.DistanceSquared(position), t.X, t.Z))
                        .Where(t => t.Distance < radius * radius)
                        .OrderBy(t => t.Distance).ThenBy(t => t.Z).ThenBy(t => t.X)
                        .Select(t => (t.Id, t.Distance));
                    CollectionAssert.AreEqual(expected, plan.Required.Select(t => (t.Tile.Id, t.Distance)),
                        $"position={position}, radius={radius}");
                    Assert.LessOrEqual(plan.Required.Count, WorldStreamer.MaximumRoots);
                }
                Assert.IsEmpty(plan.Required, "The original tutorial district must not stream at the world origin.");
                stream.Anchor = new Vector3(64, 10, 4864);
                stream.MapNumber = int.MaxValue;
                plan.Refresh(stream, 356);
                Assert.IsEmpty(plan.Required);
                stream.MapNumber = 0;
                plan.Refresh(stream, 356);
                Assert.AreEqual("map_00_09", plan.Required.Single().Tile.Id);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void SparseGridSkipsHolesAndUsesFloorAtNegativeBoundaries()
        {
            Assert.AreEqual(new Vector2Int(-1, 1), WorldTileReference.Grid(new Vector3(-.01f, 0, 512)));
            Assert.False(WorldTileReference.Published(-1, 1));
            Assert.False(WorldTileReference.Published(16, 15));
            Assert.False(WorldTileReference.Published(0, 8));
            Assert.True(WorldTileReference.Published(0, 9));
            Assert.AreEqual("map/tiles/map_12_01/unity", WorldTileReference.At(12, 1).SceneAddress);
            Assert.False(WorldTileReference.TryParse("map_1_001", out _));
            Assert.False(WorldTileReference.TryParse("map_12_01 (copy)", out _));
        }

        [TestCase("ep_dl_slide_01_01-etc_tree_04-ep_dl_slide_01_01", true)]
        [TestCase("ep_downtown_slide_corner1-standard_7-dt_sdat_arboretum pavilion_03_03", true)]
        [TestCase("dt_sdts_monorail_bend_01-dt_sdts_monorail_ag_01-dt_sdts_monorail_ag_01", true)]
        [TestCase("dt_cpap_rail_08-standard_2-dt_cpap_rail_02", true)]
        [TestCase("Slide_DL_01_01_Part01_Placeable", true)]
        [TestCase("PartSlide_Event_02", true)]
        [TestCase("Rail_CPAP_04_Part01", true)]
        [TestCase("MonorailBend_SDTS_01_Assembly", true)]
        [TestCase("MonorailCar_CPAP_01_Part01", false)]
        [TestCase("RailCrane_SLSY_01", false)]
        [TestCase("dt_cpap_monorail_car_01-monorail_plane-monorail_plane", false)]
        [TestCase("expressway256-dt_sdts_monorail_ag_01-dt_highway_ag_02", false)]
        [TestCase("etc_railings_01-1 - default-te_field_object_wood004", false)]
        public void OnlyRailSegmentsRemainVisibleToTheCameraHorizon(string name, bool track)
        {
            var tile = new GameObject("Tile");
            var material = new Material(Shader.Find("FFOne/NativeWorld"));
            try
            {
                var model = GameObject.CreatePrimitive(PrimitiveType.Cube);
                model.name = name;
                model.transform.SetParent(tile.transform);
                model.transform.position = new Vector3(1000, 10, 1000);
                var renderer = model.GetComponent<Renderer>();
                renderer.sharedMaterial = material;
                var driver = tile.AddComponent<WorldObjectRange>();
                LifecycleTest.Invoke(driver, "Awake");
                LifecycleTest.Invoke(driver, "Start");
                driver.SetHorizon(WorldObjectRange.DefaultHorizon, 5);
                driver.UpdateResidency(model.transform.position + Vector3.right * 250, true);
                Assert.AreEqual(!track, renderer.forceRenderingOff);
                var block = new MaterialPropertyBlock();
                renderer.GetPropertyBlock(block);
                Assert.AreEqual(track, block.GetVector("_FFObjectRange") == Vector4.zero);
            }
            finally
            {
                if (tile.TryGetComponent<WorldObjectRange>(out var range)) LifecycleTest.Invoke(range, "OnDestroy");
                Object.DestroyImmediate(tile);
                Object.DestroyImmediate(material);
            }
        }

        [TestCase(128)]
        [TestCase(512)]
        public void ReducedHorizonKeepsTheSliderTrackOutOfItsOwnDistanceFade(int length)
        {
            const string folder = "Assets/Environment/Infrastructure/Roads/Expressway/Prefabs/";
            var tile = new GameObject("Slider track");
            try
            {
                var model = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(
                    folder + $"Expressway_{length}_Part01.prefab"), tile.transform);
                var renderer = model.GetComponentInChildren<MeshRenderer>();
                model.transform.position += new Vector3(1000, 10, 1000) - renderer.bounds.center;
                var plaza = GameObject.CreatePrimitive(PrimitiveType.Cube);
                plaza.transform.SetParent(tile.transform);
                plaza.transform.position = renderer.bounds.center;
                plaza.transform.localScale = new Vector3(512, 2, 256);
                var surface = plaza.GetComponent<MeshRenderer>();
                surface.sharedMaterial = renderer.sharedMaterial;
                var driver = tile.AddComponent<WorldObjectRange>();
                LifecycleTest.Invoke(driver, "Awake");
                LifecycleTest.Invoke(driver, "Start");
                var block = new MaterialPropertyBlock();
                float horizon = WorldCameraProjection.GameplayHorizon(0);
                driver.SetHorizon(horizon, 0);
                surface.GetPropertyBlock(block);
                Assert.AreEqual(horizon, block.GetVector("_FFObjectRange").w, "Wide geometry keeps the selected horizon.");
                renderer.GetPropertyBlock(block);
                var range = block.GetVector("_FFObjectRange");
                if (length == 128) Assert.AreEqual(horizon, range.w, "Short sections keep the selected horizon.");
                foreach (int side in new[] { -1, 1 })
                {
                    var camera = renderer.bounds.center + Vector3.right * (side * (length * .5f - 1));
                    driver.UpdateResidency(camera, true);
                    Assert.IsFalse(renderer.forceRenderingOff);
                    Assert.Less(Vector3.Distance(camera, range), range.w - 32);
                }
                driver.SetHorizon(WorldObjectRange.DefaultHorizon, 5);
                renderer.GetPropertyBlock(block);
                Assert.AreEqual(WorldObjectRange.DefaultHorizon, block.GetVector("_FFObjectRange").w);
            }
            finally
            {
                if (tile.TryGetComponent<WorldObjectRange>(out var range)) LifecycleTest.Invoke(range, "OnDestroy");
                Object.DestroyImmediate(tile);
            }
        }

        [Test]
        public void PendingSceneryKeepsAnimationMaterialsAndResumesAfterDisable()
        {
            var tile = new GameObject("Incoming tile");
            var source = new Material(Shader.Find("FFOne/NativeWorld"));
            source.SetFloat("_DepthCutout", 0);
            source.SetFloat("_LateDstBlend", 10);
            var range = tile.AddComponent<WorldObjectRange>();
            Renderer Model()
            {
                var model = GameObject.CreatePrimitive(PrimitiveType.Cube);
                model.transform.SetParent(tile.transform);
                model.transform.position = new Vector3(1000, 10, 1000);
                var renderer = model.GetComponent<Renderer>();
                renderer.sharedMaterial = source;
                return renderer;
            }
            try
            {
                var animated = Model();
                var scenery = Model();
                var moving = Model();
                LifecycleTest.Invoke(range, "CaptureModels");
                var instance = WorldRendererMaterials.For(animated)[0];
                WorldObjectRange.MarkDynamic(moving.transform);
                LifecycleTest.Invoke(range, "Start");
                Assert.IsTrue(range.Preparing);
                Assert.IsTrue(scenery.forceRenderingOff);
                Assert.IsFalse(moving.forceRenderingOff);
                LifecycleTest.Invoke(range, "OnDisable");
                Assert.IsFalse(scenery.forceRenderingOff);
                LifecycleTest.Invoke(range, "OnEnable");
                Assert.IsTrue(scenery.forceRenderingOff);
                range.SetHorizon(340, 5);
                for (int i = 0; i < 3 && range.Preparing; i++) LifecycleTest.Invoke(range, "PrepareBatch");
                Assert.IsNull(range.PreparationError);
                Assert.IsFalse(range.Preparing);
                Assert.AreSame(instance, animated.sharedMaterial);
                Assert.IsFalse(instance.GetShaderPassEnabled("FFCharacterOutline"));
                Assert.IsTrue(source.GetShaderPassEnabled("FFCharacterOutline"));
                range.UpdateResidency(scenery.transform.position, true);
                Assert.IsFalse(scenery.forceRenderingOff);
                range.UpdateResidency(scenery.transform.position + Vector3.right * 500, true);
                Assert.IsTrue(scenery.forceRenderingOff);
                Assert.IsFalse(moving.forceRenderingOff);
            }
            finally
            {
                foreach (var owner in tile.GetComponentsInChildren<WorldRendererMaterials>())
                    LifecycleTest.Invoke(owner, "OnDestroy");
                LifecycleTest.Invoke(range, "OnDestroy");
                Object.DestroyImmediate(tile);
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void SiblingPartsShareRangeOnlyWithinTheirTileAndKeepIndividualCpuLimits()
        {
            var root = new GameObject("Range test");
            var material = new Material(Shader.Find("FFOne/NativeWorld"));
            try
            {
                var tile = new GameObject("Tile");
                var other = new GameObject("Other tile");
                tile.transform.SetParent(root.transform);
                other.transform.SetParent(root.transform);
                Renderer Part(GameObject parent, int index, bool near)
                {
                    var model = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    model.name = $"Part {index}";
                    if (near) model.tag = "NearScenery";
                    model.transform.SetParent(parent.transform);
                    model.transform.position = new Vector3(1000 + index, 10, 1000);
                    model.transform.localScale = Vector3.one * 14;
                    var renderer = model.GetComponent<Renderer>();
                    renderer.sharedMaterial = material;
                    return renderer;
                }

                var first = Part(tile, 0, false);
                var second = Part(tile, 1, true);
                var separate = Part(other, 0, false);
                var driver = tile.AddComponent<WorldObjectRange>();
                var neighbor = other.AddComponent<WorldObjectRange>();
                LifecycleTest.Invoke(driver, "Awake");
                LifecycleTest.Invoke(neighbor, "Awake");
                driver.ShareBounds(first.transform, second.transform);
                LifecycleTest.Invoke(driver, "Start");
                LifecycleTest.Invoke(neighbor, "Start");
                // An open editor scene can have its own MainCamera and far clip.
                driver.SetHorizon(WorldObjectRange.DefaultHorizon, 5);
                neighbor.SetHorizon(WorldObjectRange.DefaultHorizon, 5);
                var block = new MaterialPropertyBlock();
                first.GetPropertyBlock(block);
                Vector4 range = block.GetVector("_FFObjectRange");
                Assert.AreEqual(WorldObjectRange.DefaultHorizon, range.w);
                second.GetPropertyBlock(block);
                Assert.AreEqual(range, block.GetVector("_FFObjectRange"));
                var center = new Vector3(range.x, range.y, range.z);
                driver.UpdateResidency(center + Vector3.right * 129, true);
                Assert.IsFalse(second.forceRenderingOff);
                driver.UpdateResidency(center + Vector3.right * 130, true);
                Assert.IsFalse(first.forceRenderingOff);
                Assert.IsTrue(second.forceRenderingOff);
                var far = center + Vector3.right * range.w;
                driver.UpdateResidency(far, true);
                neighbor.UpdateResidency(far, true);
                Assert.IsTrue(first.forceRenderingOff);
                driver.SetHorizon(512, 5);
                driver.UpdateResidency(far, false);
                Assert.IsFalse(first.forceRenderingOff);
                Assert.IsTrue(second.forceRenderingOff);
                Assert.IsTrue(separate.forceRenderingOff);

                WorldObjectRange.MarkDynamic(first.transform);
                driver.UpdateResidency(far + Vector3.right * 500, true);
                Assert.IsFalse(first.forceRenderingOff);
                Assert.IsFalse(second.forceRenderingOff);
                second.GetPropertyBlock(block);
                Assert.AreEqual(Vector4.zero, block.GetVector("_FFObjectRange"));
                Assert.IsTrue(separate.forceRenderingOff);
            }
            finally
            {
                foreach (var range in root.GetComponentsInChildren<WorldObjectRange>())
                    LifecycleTest.Invoke(range, "OnDestroy");
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(material);
            }
        }
    }

    public sealed class CoordinateStreamingPlayTests
    {
        GameObject owner;

        [UnityTest]
        public IEnumerator TechSquareChangesFromTutorialToFloodedShore()
        {
            yield return new EnterPlayMode();
            yield return ExerciseTechSquare();
        }

        IEnumerator ExerciseTechSquare()
        {
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();

            owner = new GameObject("Tech Square");
            owner.SetActive(false);
            var stream = owner.AddComponent<WorldStreamer>();
            stream.terrainMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/World/Settings/Terrain.mat");
            stream.sun = new GameObject("Sun", typeof(Light)).GetComponent<Light>();
            stream.sun.transform.SetParent(owner.transform, false);
            stream.sun.type = LightType.Directional;
            stream.sun.transform.rotation = Quaternion.Euler(48, 75, 0);
            var camera = new GameObject("Shore", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(owner.transform, false);
            camera.fieldOfView = 52;
            camera.farClipPlane = WorldObjectRange.DefaultHorizon;
            var sky = camera.gameObject.AddComponent<Skybox>();
            sky.material = Content.ContentAssets.Load<Tutorial.TutorialContent>("Tutorial/Content").Skybox;
            var projection = camera.gameObject.AddComponent<WorldCameraProjection>();
            stream.View = camera;
            var target = RenderTexture.GetTemporary(1280, 720, 24);
            camera.targetTexture = target;
            try
            {
                Tutorial.TutorialController.SelectTutorialScenes(stream);
                projection.Configure(stream, true);
                stream.Anchor = camera.transform.position = Tutorial.TutorialController.StartPosition;
                owner.SetActive(true);
                yield return WaitForScene(stream, "map_11_00");
                Assert.True(stream.CanMove);
                Assert.NotNull(stream.SurfaceAt(stream.Anchor));
                CollectionAssert.Contains(stream.LoadedSceneTileIds, "map_01_01");
                CollectionAssert.Contains(stream.LoadedSceneTileIds, "map_00_01");
                CollectionAssert.DoesNotContain(stream.LoadedSceneTileIds, "map_12_00");
                Assert.True(stream.TilePresented("map_12_00"));
                Assert.NotNull(stream.SurfaceAt(Tutorial.TutorialController.ToWorld(473.35745f, -100.82626f, 631.1213f)));
                CollectionAssert.DoesNotContain(stream.LoadedSceneTileIds, "map_11_00");
                CollectionAssert.Contains(stream.LoadedSceneTileIds, "map_11_01");
                yield return ShoreView("channel", true);
                yield return ShoreView("tutorial");
                stream.Anchor = camera.transform.position = Tutorial.TutorialController.ToWorld(596.12f, -133, 985.67f);
                yield return WaitForScene(stream, "map_11_00");
                Assert.True(stream.CanMove);
                Assert.NotNull(stream.SurfaceAt(stream.Anchor));

                owner.SetActive(false);
                stream.Tutorial = false;
                sky.material = null;
                projection.Configure(stream, false);
                owner.SetActive(true);
                yield return ShoreView("future");
                CollectionAssert.DoesNotContain(stream.LoadedSceneTileIds, "map_01_01");
                CollectionAssert.DoesNotContain(stream.LoadedSceneTileIds, "map_00_01");
                CollectionAssert.Contains(stream.LoadedSceneTileIds, "map_11_00");
                CollectionAssert.Contains(stream.LoadedSceneTileIds, "map_12_00");
                for (int x = 0; x < 3; x++)
                for (int z = 0; z < 3; z++)
                    Assert.False(stream.Includes(x, z), WorldTileReference.IdAt(x, z));
                Assert.True(stream.CanMove);
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(target);
            }

            IEnumerator ShoreView(string phase, bool channel = false)
            {
                stream.Anchor = camera.transform.position = channel
                    ? new Vector3(6090, 65, 347)
                    : new Vector3(5790, 37, 392);
                camera.transform.LookAt(channel ? new Vector3(6110, -110, 465) : new Vector3(5700, -44, 265));
                yield return WaitForScene(stream, "map_11_00");
                for (int i = 0; i < 10; i++) yield return null;
                Assert.True(sky.material, phase);
                var previous = RenderTexture.active;
                var frame = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
                try
                {
                    RenderTexture.active = target;
                    frame.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    System.IO.Directory.CreateDirectory("Logs/TechSquare");
                    System.IO.File.WriteAllBytes("Logs/TechSquare/shore-" + phase + ".png", frame.EncodeToPNG());
                }
                finally
                {
                    RenderTexture.active = previous;
                    Object.Destroy(frame);
                }
            }
        }

        [UnityTest]
        public IEnumerator AddressablesLoadSparseGridAndReleaseWaterAfterAWarp()
        {
            yield return new EnterPlayMode();
            var active = SceneManager.GetActiveScene();
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();

            Assert.AreEqual(170, WorldTileReference.All().Length);
            Assert.IsFalse(WorldTileReference.HasCollision(0, 0));
            Assert.IsTrue(WorldTileReference.HasCollision(0, 1));

            owner = new GameObject("Coordinate streaming check");
            var camera = new GameObject("Streaming camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(owner.transform, false);
            camera.fieldOfView = 30;
            camera.aspect = 1;
            camera.farClipPlane = 340;
            camera.cullingMask = 0;
            var sceneWorld = new GameObject("World");
            sceneWorld.SetActive(false);
            sceneWorld.transform.SetParent(owner.transform, false);
            var stream = sceneWorld.AddComponent<WorldStreamer>();
            stream.View = camera;
            // The eastern edge loads three scenes and borrows water from the next column.
            var shore = new Vector3(8128, 10, 768);
            var shoreScenes = new[] { "map_15_00", "map_15_01", "map_15_02" };
            stream.Anchor = camera.transform.position = shore;
            camera.gameObject.AddComponent<WorldCameraProjection>().Configure(stream, false);
            sceneWorld.SetActive(true);
            yield return WaitForScene(stream, "map_15_01");
            var firstScene = stream.PresentedScenes.Single(scene => WorldTileReference.SceneId(scene.name) == "map_15_01");
            Assert.AreEqual(active, SceneManager.GetActiveScene());
            CollectionAssert.AreEquivalent(shoreScenes, stream.LoadedSceneTileIds);
            Assert.Greater(stream.NeighborWaterVisuals, 0);
            Assert.Greater(stream.ColliderCount, 0);

            stream.Anchor = camera.transform.position = new Vector3(64, 10, 4864);
            yield return WaitForScene(stream, "map_00_09");
            Assert.AreEqual(active, SceneManager.GetActiveScene());
            CollectionAssert.AreEqual(new[] { "map_00_09" }, stream.LoadedSceneTileIds);
            Assert.AreEqual(0, stream.NeighborWaterVisuals);
            Assert.False(firstScene.isLoaded);

            sceneWorld.SetActive(false);
            Assert.False(stream.IsReady);
            Assert.Zero(stream.ResidentTiles);
            Assert.Zero(stream.VisualCount);
            Assert.Zero(stream.ColliderCount);
            Assert.Zero(stream.NeighborWaterVisuals);
            stream.Anchor = camera.transform.position = shore;
            sceneWorld.SetActive(true);
            yield return WaitForScene(stream, "map_15_01");
            Assert.Greater(stream.NeighborWaterVisuals, 0);
            Assert.Greater(stream.ColliderCount, 0);
            Assert.AreEqual(active, SceneManager.GetActiveScene());

            // Leave during an Addressables request, then reuse the same scene object
            // before the old request completes. Its scene must not survive the exit.
            stream.Anchor = camera.transform.position = new Vector3(64, 10, 4864);
            float deadline = Time.realtimeSinceStartup + 120;
            while (stream.PendingSceneLoads == 0)
            {
                yield return null;
                Assert.That(stream.LastError, Is.Null.Or.Empty);
                Assert.Less(Time.realtimeSinceStartup, deadline);
            }
            sceneWorld.SetActive(false);
            Assert.False(stream.CanMove);
            stream.Anchor = camera.transform.position = shore;
            sceneWorld.SetActive(true);
            yield return WaitForScene(stream, "map_15_01");
            Assert.True(stream.CanMove);
            CollectionAssert.AreEquivalent(shoreScenes,
                WorldDistrictSmoke.LoadedCells().Select(scene => WorldTileReference.SceneId(scene.name)));
            Assert.AreEqual(active, SceneManager.GetActiveScene());
        }

        [UnityTest]
        public IEnumerator CharacterEntryResolvesTheLoadedSceneBeforePresentingTheTile()
        {
            yield return new EnterPlayMode();
            var initialization = Content.ContentAssets.InitializeAsync();
            while (!initialization.IsCompleted) yield return null;
            initialization.GetAwaiter().GetResult();

            owner = new GameObject("Character entry streaming");
            var stream = owner.AddComponent<WorldStreamer>();
            stream.Anchor = WorldCoordinates.FromServer(486752, 381662, -5172);
            yield return WaitForScene(stream, "map_09_07");

            var scene = stream.PresentedScenes.Single(cell => WorldTileReference.SceneId(cell.name) == "map_09_07");
            Assert.True(WorldTileReference.TryParse(scene.name, out var grid), scene.name);
            Assert.AreEqual(new Vector2Int(9, 7), grid);
            Assert.AreSame(stream, WorldStreamer.ForScene(scene));
            CollectionAssert.AreEqual(stream.LoadedTileIds, stream.LoadedSceneTileIds);
            Assert.True(stream.CanMove);
        }

        static IEnumerator WaitForScene(WorldStreamer stream, string id)
        {
            float deadline = Time.realtimeSinceStartup + 120;
            do
            {
                yield return null;
                Assert.That(stream.LastError, Is.Null.Or.Empty);
                Assert.Less(Time.realtimeSinceStartup, deadline, id);
            }
            while (!stream.IsReady || stream.PendingTiles != 0 || !stream.TilePresented(id));
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (owner) Object.Destroy(owner);
            yield return null;
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
    }
}

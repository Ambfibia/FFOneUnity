using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Tests
{
    public sealed class WorldSourceBindingsTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void WorldPickupsRequireOneGrantAndOneMatchingRecentDeath(bool grantFirst)
        {
            var drops = new FusionMatterDrops();
            var point = new Vector3(3, 5, 6);
            Vector3? first = grantFirst ? null : point;
            Vector3? second = grantFirst ? point : null;
            Assert.IsFalse(drops.Match(4, first, 1, out _));
            Assert.IsFalse(drops.Match(5, second, 1, out _));
            Assert.IsTrue(drops.Match(4, second, 1.1f, out var source));
            Assert.AreEqual(point, source);
            Assert.IsFalse(drops.Match(4, second, 1.2f, out _));
            Assert.IsFalse(drops.Match(4, first, 3, out _));
            drops.Clear();
            Assert.IsFalse(drops.Match(4, second, 3.1f, out _));
        }

        [Test]
        public void RaceSporeGlowFollowsPickupVisibilityAndKeepsItsOwnMaterial([NUnit.Framework.Range(1, 6)] int variant)
        {
            const string path = "Assets/Environment/Interactive/Devices/FusionRing/Prefabs/FusionRing_Assembly_";
            var root = new GameObject("Race spore fixture");
            var trigger = root.AddComponent<WorldRaceRing>();
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>($"{path}{variant:00}.prefab");
                var model = Object.Instantiate(prefab, root.transform);
                var parts = model.GetComponentsInChildren<MeshRenderer>(true);
                Assert.That(parts, Has.Length.EqualTo(3));
                var plane = parts.Single(r => r.sharedMaterial.GetFloat("_DstBlend") == (float)UnityEngine.Rendering.BlendMode.One);
                var original = plane.sharedMaterial;
                trigger.Key = "pod";
                ((SphereCollider)trigger.Volume).radius = 1;
                trigger.Models = new[] { model.transform };
                LifecycleTest.Invoke(trigger, "Awake");
                LifecycleTest.Invoke(trigger, "OnEnable");
                var ring = WorldRaceRing.Loaded.Single(r => r.Renderers.Contains(plane));
                Assert.AreEqual(root.scene.name + "/pod", ring.UniqueKey);
                Assert.IsTrue(parts.All(r => !r.enabled));
                ring.Show(true);
                Assert.IsTrue(ring.Volume.enabled);
                Assert.IsTrue(parts.All(r => r.enabled));
                var glow = plane.sharedMaterial;
                Assert.AreNotSame(original, glow);
                Assert.AreSame(original.mainTexture, glow.mainTexture);
                Assert.AreEqual((float)UnityEngine.Rendering.CullMode.Off, glow.GetFloat("_Cull"));
                Assert.AreEqual(0f, glow.GetFloat("_ZWrite"));
                Assert.AreEqual(original.GetVector("_Emission"), glow.GetVector("_Emission"));
                var floor = glow.GetVector("_AmbColor") * glow.GetFloat("_AmbientEnabled") * .2f;
                Assert.That(floor.y, Is.GreaterThan(.5f));
                Assert.That(floor.z, Is.GreaterThan(.5f));
                Assert.That(floor.x, Is.LessThan(floor.z));
                ring.Show(false);
                Assert.IsFalse(ring.Volume.enabled);
                Assert.IsTrue(parts.All(r => !r.enabled), "Collecting a spore must also hide its additive plane.");
            }
            finally
            {
                LifecycleTest.Invoke(trigger, "OnDisable");
                Assert.False(WorldRaceRing.Loaded.Contains(trigger));
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void NanoStationAdditivePanelsPreserveRgbUnderZeroAlpha()
        {
            const string root = "Assets/Characters/NPCs/npc_nano_station";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(root + "/Prefabs/npc_nano_station.prefab");
            var materials = prefab.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .Distinct().ToArray();
            var shell = materials.Where(m => m.GetFloat("_DstBlend") != (int)UnityEngine.Rendering.BlendMode.One &&
                m.GetFloat("_ZWrite") == 1).ToArray();
            Assert.That(shell.Length, Is.EqualTo(2));
            var panels = materials.Where(m => m.GetFloat("_DstBlend") == (int)UnityEngine.Rendering.BlendMode.One &&
                    m.mainTexture.name.StartsWith("dt_cpch_gm_machine_", System.StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.That(panels.Length, Is.EqualTo(3));
            foreach (var material in panels)
            {
                var path = AssetDatabase.GetAssetPath(material.mainTexture);
                var importer = (TextureImporter)AssetImporter.GetAtPath(path);
                Assert.That(importer.alphaIsTransparency, Is.False, path);
                Assert.That(material.GetFloat("_SrcBlend"), Is.EqualTo((int)UnityEngine.Rendering.BlendMode.One));
                Assert.That(material.renderQueue, Is.GreaterThan(shell.Max(m => m.renderQueue)),
                    "The depth-writing glow must never draw before the shell when the camera tilts.");
            }
            var glow = materials.Where(m => m.GetFloat("_Cull") == 0 && m.GetFloat("_ZWrite") == 0).ToArray();
            Assert.That(glow.Length, Is.EqualTo(6));
            foreach (var material in glow)
            {
                Assert.That(material.GetFloat("_FFLateGlow"), Is.EqualTo(1), material.name);
                Assert.That(material.GetFloat("_OutlineCull"), Is.Zero, material.name);
            }
        }

        [Test]
        public void BarrierSurfacesJoinAcrossSlopesAndCornersButNotSeparateFloors()
        {
            var a = new WorldBarrierField.Panel(Vector3.zero, Vector3.right, 25);
            var b = new WorldBarrierField.Panel(new Vector3(40, 4, 0), Vector3.left, 25);
            var c = new WorldBarrierField.Panel(new Vector3(60, 6, 20), Vector3.forward, 25);
            var lower = new WorldBarrierField.Panel(new Vector3(-30, -185, 0), Vector3.right, 25);
            var panels = new List<WorldBarrierField.Panel> { a, b, c, lower };

            Assert.IsTrue(WorldBarrierField.FindEnd(a, a.Right, panels, out var fromA, out var neighbour));
            Assert.AreEqual(b.Emitter, neighbour.Emitter);
            Assert.IsTrue(WorldBarrierField.FindEnd(b, b.Right, panels, out var fromB, out _));
            Assert.AreEqual(new Vector3(20, 2, 0), fromA);
            Assert.AreEqual(fromA, fromB);
            Assert.IsTrue(WorldBarrierField.FindEnd(b, -b.Right, panels, out var corner, out _));
            Assert.IsTrue(WorldBarrierField.FindEnd(c, -c.Right, panels, out var reverse, out _));
            Assert.AreEqual(new Vector3(60, 5, 0), corner);
            Assert.AreEqual(corner, reverse);
            Assert.IsFalse(WorldBarrierField.FindEnd(a, -a.Right, panels, out var open, out var absent));
            Assert.AreEqual(Vector4.zero, absent.Emitter);
            Assert.AreEqual(Vector3.left * 25, open);
        }

        [TestCase("map_01_01")]
        [TestCase("map_02_04")]
        public void BarrierSurfacesKeepBlueGeneratorAndCombineWavesOnOneField(string tile)
        {
            var root = new GameObject(tile);
            var panel = root.AddComponent<WorldBarrierPanel>();
            var nodes = new Dictionary<int, Transform>();
            MeshRenderer Add(int id, string guid)
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid));
                var model = Object.Instantiate(prefab, root.transform).transform;
                model.localScale = Vector3.one * 0.1363362f;
                nodes.Add(id, model);
                return model.GetComponentInChildren<MeshRenderer>(true);
            }
            try
            {
                var body = Add(4959, "6c043132614b1ce479b2b7255049a8ad");
                var glow = Add(5531, "432aecc22ada2f747ad68723b3ebb55f");
                var field = Add(5516, "b1bb31441ab710743b40361c2b7e6798");
                const string wave = "110a6eaf767524644b4c2f5bf9f6cdc0";
                var unrelated = Add(5582, wave);
                int[] oldSurfaces = { 4890, 5514, 5515, 5517, 5518, 5519, 5520, 5521, 5529, 5530, 5645, 5646 };
                var waves = oldSurfaces.Select(id => Add(id, wave)).ToArray();
                var bodyBounds = body.bounds;
                var glowBounds = glow.bounds;
                panel.Generator = nodes[4959];
                panel.Glow = nodes[5531];
                panel.Surface = nodes[5516];
                panel.Marker = nodes[4890];
                panel.Waves = oldSurfaces.Skip(1).Select(id => nodes[id]).ToArray();
                LifecycleTest.Invoke(panel, "Awake");
                LifecycleTest.Invoke(panel, "OnEnable");
                LifecycleTest.Invoke(panel, "Start");
                Assert.True(panel.Ready);
                Assert.IsFalse(root.GetComponentsInChildren<Transform>().Any(t => t.name == "Effect EPbarrier"));
                Assert.That(waves.All(r => !r.enabled), Is.True);
                Assert.IsTrue(unrelated.enabled);
                Assert.IsTrue(body.enabled && glow.enabled);
                Assert.AreEqual(bodyBounds, body.bounds);
                Assert.AreEqual(glowBounds, glow.bounds);
                Assert.That(glow.sharedMaterial.GetVector("_Emission").z, Is.GreaterThan(0.9f));
                Assert.IsTrue(field.enabled);
                Assert.AreEqual("FFOne/InfectedZoneBarrier", field.sharedMaterial.shader.name);
                Assert.IsFalse(ShaderUtil.ShaderHasError(field.sharedMaterial.shader));
                Assert.AreEqual("InfectedZoneBarrier_Albedo", field.sharedMaterial.mainTexture.name);
                var properties = new MaterialPropertyBlock();
                field.GetPropertyBlock(properties);
                Assert.That(properties.GetVector("_Emitter").w, Is.EqualTo(16.465f).Within(.02f));
                Assert.That(field.bounds.size.x, Is.EqualTo(32.93f).Within(0.03f));
            }
            finally
            {
                LifecycleTest.Invoke(panel, "OnDisable");
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void SiblingModelsAndLauncherWorkWithoutASceneController()
        {
            var root = new GameObject("Authored cell");
            var trigger = new GameObject("Launcher").AddComponent<WorldSceneLauncher>();
            trigger.transform.SetParent(root.transform, false);
            try
            {
                var first = new GameObject("First").AddComponent<MeshRenderer>();
                var second = new GameObject("Second").AddComponent<MeshRenderer>();
                foreach (var renderer in new[] { first, second })
                {
                    renderer.transform.SetParent(root.transform);
                }
                var board = new GameObject("Board").AddComponent<WorldBillboard>();
                board.transform.SetParent(root.transform, false);
                board.Models = new[] { first.transform, second.transform };
                trigger.Models = new[] { second.transform };
                LifecycleTest.Invoke(board, "Awake");
                LifecycleTest.Invoke(trigger, "OnEnable");
                Assert.AreEqual(2, root.GetComponentsInChildren<MeshRenderer>().Length);
                Assert.False(first.TryGetComponent<WorldObjectRange>(out _));
                Assert.False(second.TryGetComponent<WorldObjectRange>(out _));
                Assert.AreSame(board.transform, first.transform.parent);
                Assert.AreSame(board.transform, second.transform.parent);
                var launcher = trigger.Launcher;
                Assert.AreSame(trigger, launcher.Owner);
                Assert.AreSame(second, launcher.Models.Single());
                LifecycleTest.Invoke(trigger, "OnDisable");
                Assert.IsNull(trigger.Launcher);
                Assert.False(launcher.Active);
                LifecycleTest.Invoke(trigger, "OnEnable");
                Assert.AreNotSame(launcher, trigger.Launcher);
            }
            finally
            {
                LifecycleTest.Invoke(trigger, "OnDisable");
                Object.DestroyImmediate(root);
            }
        }

        // Warp 24 and 81 lead to the two versions of Fusion Numbuh Two's lair.
        [TestCase("map_14_14", 3)]
        [TestCase("map_15_14", 4)]
        public void FusionSporeVariantsShareTheSlowerPulseInBothLairs(string tile, int variants)
        {
            EnvironmentCellBinding.Read(tile, scene =>
            {
                var shells = scene.GetComponentsInChildren<WorldLightRange>(true)
                    .Where(range => range.Glow).Select(range => range.Glow).ToHashSet();
                var clips = new HashSet<WorldAnimationClip>();
                foreach (var animation in scene.GetComponentsInChildren<WorldSceneAnimation>(true))
                {
                    foreach (var target in animation.Targets)
                    foreach (var renderer in WorldObjectRange.RenderersOf(target.Models))
                    {
                        if (!shells.Remove(renderer)) continue;
                        var clip = animation.Clip;
                        Assert.True(animation.PlayAutomatically);
                        Assert.True(clip.Materials.Any(curve => curve.Target == target.Slot && curve.Attribute == "_Emission.r"));
                        clips.Add(clip);
                    }
                }
                Assert.IsEmpty(shells, "All glowing shells must have an emission track.");
                Assert.AreEqual(variants, clips.Count);
                foreach (var clip in clips)
                    Assert.That(clip.Duration / clip.PlaybackSpeed, Is.EqualTo(10).Within(.001f), clip.name);
                return true;
            });
        }

        [TestCase("map_04_05", 1)]
        [TestCase("map_06_03", 4)]
        public void MonorailPlatformsCarryTheAnimatedRingPivotsAndCollidersTogether(string tile, int expected)
        {
            var clip = AssetDatabase.LoadAssetAtPath<WorldAnimationClip>(
                "Assets/Environment/Animation/Tracks/Plane01_2dd9518500.asset");
            Assert.IsNotNull(clip);
            EnvironmentCellBinding.Read(tile, scene =>
            {
                var animations = scene.GetComponentsInChildren<WorldSceneAnimation>(true).Where(a => a.Clip == clip).ToArray();
                Assert.AreEqual(expected, animations.Length);
                var platforms = scene.GetComponentsInChildren<MovingWorldPlatform>(true);
                foreach (var animation in animations)
                {
                    // The initial bind must finish before the first platform step.
                    // A late bind rotates the rings around the car's departure point.
                    Assert.True(animation.AnimatePhysics);
                    var anchor = animation.transform.parent;
                    var platform = platforms.Single(p => p.Models.Contains(anchor));
                    Assert.That(Vector3.Distance(anchor.position, platform.transform.position), Is.LessThan(.001f));
                    var targets = animation.Targets.SelectMany(target => target.Models).ToArray();
                    Assert.True(targets.Any(model => model.GetComponentInChildren<Collider>(true)));
                    CollectionAssert.AreEquivalent(animation.Visibility, targets);
                    foreach (var part in targets)
                        Assert.False(platforms.Any(p => p.Models.Contains(part)), "Only the animation rig owns " + part.name);
                }
                return true;
            });
        }

        [TestCase("map_01_01")]
        [TestCase("map_02_12")]
        [TestCase("map_14_01")]
        [TestCase("map_12_15")]
        public void SceneComponentsSurviveReactivationAndUnregisterOnUnload(string tile)
        {
            var scene = EnvironmentWorldWorkspace.OpenPreview(tile);
            int budget = WorldEffectParticles.BudgetParticles;
            int slopes = WorldSlope.Loaded.Count, rings = WorldRaceRing.Loaded.Count;
            try
            {
                var cell = EnvironmentCellBinding.Validate(scene, tile);
                var components = cell.GetComponentsInChildren<MonoBehaviour>()
                    .Where(c => c && c.isActiveAndEnabled && c is WorldSceneZipline or WorldSceneLauncher or
                        WorldSceneJumpPad or WorldSceneSlope or WorldRaceRing or WorldSceneEffect or
                        WorldObjectRange or WorldBillboard or WorldSceneAnimation or MovingWorldPlatform or WorldBarrierPanel)
                    .ToArray();

                void AssertRegistrations(bool active)
                {
                    int Count<T>() => active ? components.OfType<T>().Count() : 0;
                    foreach (var trigger in components.OfType<WorldTrigger>())
                    {
                        Assert.True(trigger.Volume && trigger.Volume.isTrigger && trigger.Volume.gameObject == trigger.gameObject);
                        if (trigger is WorldSceneLauncher cannon) Assert.AreEqual(active, cannon.Launcher != null, tile);
                        if (trigger is WorldSceneZipline cable) Assert.AreEqual(active, cable.Route != null, tile);
                        if (trigger is WorldSceneJumpPad pad) Assert.AreEqual(active, pad.Pad != null, tile);
                    }
                    Assert.AreEqual(slopes + Count<WorldSceneSlope>(), WorldSlope.Loaded.Count, tile);
                    Assert.AreEqual(rings + Count<WorldRaceRing>(), WorldRaceRing.Loaded.Count, tile);
                }

                // Only the disposable preview participates in the editor's lifecycle.
                var activeRoots = cell.GetRootGameObjects().Where(root => root.activeSelf).ToArray();
                void SetActive(bool active)
                {
                    foreach (var root in activeRoots) root.SetActive(active);
                }
                SetActive(false);
                foreach (var component in components) component.runInEditMode = true;
                SetActive(true);
                foreach (var playback in cell.GetComponentsInChildren<FFOne.Tutorial.TutorialEffectPlayback>(true))
                    playback.runInEditMode = true;

                AssertRegistrations(true);
                Assert.IsTrue(components.OfType<WorldSceneAnimation>().All(a => a.Ready), tile);
                Assert.IsTrue(components.OfType<WorldSceneEffect>().All(e => e.Ready), tile);
                Assert.IsTrue(components.OfType<MovingWorldPlatform>().All(p => p.Ready), tile);
                Assert.IsTrue(components.OfType<WorldBillboard>().All(b => b.Ready), tile);
                Assert.IsTrue(cell.GetComponentInChildren<WorldObjectRange>().isActiveAndEnabled, tile);

                SetActive(false);
                AssertRegistrations(false);
                Assert.IsTrue(components.OfType<WorldSceneEffect>().All(e => !e.Ready), tile);
                SetActive(true);
                AssertRegistrations(true);
                Assert.IsTrue(components.OfType<WorldSceneEffect>().All(e => e.Ready), tile);
                Assert.IsTrue(cell.GetComponentInChildren<WorldObjectRange>().isActiveAndEnabled, tile);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
            Assert.AreEqual(budget, WorldEffectParticles.BudgetParticles);
            Assert.AreEqual(slopes, WorldSlope.Loaded.Count);
            Assert.AreEqual(rings, WorldRaceRing.Loaded.Count);
        }


        const string CompleteTrees = "Assets/Environment/Vegetation/Trees/Complete/";

        internal static void AssertTree(MeshCollider collider, string path)
        {
            var tree = collider.gameObject;
            string name = Path.GetFileNameWithoutExtension(path);
            Assert.AreEqual(CompleteTrees + "Prefabs/" + name + ".prefab", path);
            Assert.IsTrue(PrefabUtility.IsAnyPrefabInstanceRoot(tree), path);
            CollectionAssert.AreEquivalent(
                new[] { typeof(Transform), typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider) },
                tree.GetComponents<Component>().Select(c => c ? c.GetType() : null), path);

            string modelPath = CompleteTrees + "Models/" + name + ".glb";
            var trunk = AssertTreeVisual(tree, modelPath);
            var inherited = PrefabUtility.GetCorrespondingObjectFromSource(collider);
            Assert.IsTrue(inherited && inherited.sharedMesh == collider.sharedMesh, path);
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(inherited));
            Assert.AreSame(trunk, collider.sharedMesh, path);
            Assert.IsFalse(collider.convex || collider.isTrigger, path);
            Assert.IsTrue(trunk.HasPreBakeCollisionMesh(false), path);

            Assert.AreEqual(inherited.transform.childCount, tree.transform.childCount, path);
            Assert.That(tree.transform.childCount, Is.InRange(name == "Tree_02" ? 1 : 0, 1), path);
            if (tree.transform.childCount == 0) return;

            var foliage = tree.transform.GetChild(0);
            Assert.AreEqual("Foliage", foliage.name, path);
            Assert.AreEqual(0, foliage.childCount, path);
            CollectionAssert.AreEquivalent(
                new[] { typeof(Transform), typeof(MeshFilter), typeof(MeshRenderer) },
                foliage.GetComponents<Component>().Select(c => c ? c.GetType() : null), path);
            Assert.AreSame(inherited.transform.GetChild(0), PrefabUtility.GetCorrespondingObjectFromSource(foliage), path);
            Assert.AreNotSame(trunk, AssertTreeVisual(foliage.gameObject, modelPath), path);
        }

        static Mesh AssertTreeVisual(GameObject part, string modelPath)
        {
            var filter = part.GetComponent<MeshFilter>();
            var mesh = filter.sharedMesh;
            Assert.AreEqual(modelPath, AssetDatabase.GetAssetPath(mesh), part.name);
            Assert.AreSame(PrefabUtility.GetCorrespondingObjectFromSource(filter).sharedMesh, mesh, modelPath);
            var materials = part.GetComponent<MeshRenderer>().sharedMaterials;
            Assert.IsTrue(materials.Length > 0 && materials.Length == mesh.subMeshCount &&
                materials.All(m => m && m.shader && m.shader.name != "Hidden/InternalErrorShader"), modelPath);
            return mesh;
        }

        const int FloodedSquareVisuals = 66 + 11;
        const int FloodedSquareColliders = 19 + 4;

        [Test]
        public void FloodedTechSquareMapMatchesTheSavedSceneAtBothScales()
        {
            var cell = WorldTileReference.At(11, 0);
            byte[] generated = EnvironmentCellBinding.Read(cell.Id, scene => WorldMapGenerator.RenderFloodedTile(scene, cell));
            Assert.AreEqual(WorldMapGenerator.Output, Content.ContentPaths.ResourcePath(UI.WorldMapArt.FloodedArt));
            var map = new Texture2D(2, 2);
            var saved = new Texture2D(2, 2);
            try
            {
                Assert.True(map.LoadImage(generated));
                Assert.True(saved.LoadImage(File.ReadAllBytes(WorldMapGenerator.Output)));
                Assert.AreEqual(128, map.width);
                Assert.AreEqual(256, map.height);
                CollectionAssert.AreEqual(map.GetPixels32(), saved.GetPixels32(),
                    "Rebuild the flooded square map after changing the scene.");
                var detail = map.GetPixels(0, 0, 128, 128);
                var overview = map.GetPixels(0, 128, 128, 128);
                Assert.That(detail.Select(p => p.a > 0), Is.EqualTo(overview.Select(p => p.a > 0)));
                Assert.Greater(detail.Max(p => p.b), overview.Max(p => p.b));
                Assert.True(map.GetPixels(1, 74, 11, 14).Any(p => p.a > .5f), "Ship");
                Assert.True(map.GetPixels(13, 39, 9, 17).Any(p => p.a > .5f), "DexTech");
                Assert.True(map.GetPixels(0, 104, 49, 24).Any(p => p.a > .5f), "Northern apartments");
                Assert.True(map.GetPixels(49, 116, 79, 12).All(p => p.a == 0), "Open water east of the apartments");
            }
            finally
            {
                Object.DestroyImmediate(saved);
                Object.DestroyImmediate(map);
            }
        }

        [Test]
        public void FloodedTechSquareKeepsDexTechAndTheShipAtTheirWorldPositions()
        {
            // Compare the same physical parts. Compound prefab pivots differ from the
            // original scene placements, particularly on the tilted ship.
            const string headquarters = "Assets/Environment/Buildings/Landmarks/DexTechHeadquarters_SDTS/Prefabs/DexTechHeadquarters_SDTS_01_Part07.prefab";
            const string hull = "Assets/Environment/Vehicles/Spacecraft/DexterShip_DLFL/Prefabs/DexterShip_DLFL_Part01.prefab";
            Pose Part(Scene cell, string path)
            {
                var mesh = AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponentInChildren<MeshFilter>(true).sharedMesh;
                var part = cell.GetComponentsInChildren<MeshFilter>(true).Single(filter => filter.sharedMesh == mesh).transform;
                return new Pose(part.position, part.rotation);
            }

            var past = EnvironmentCellBinding.Read("map_06_05", cell => Part(cell, headquarters));
            var flight = EnvironmentCellBinding.Read("map_01_01", cell => Part(cell, hull));
            const string shore = "Assets/Environment/Buildings/Landmarks/BuildingA_SDTS/Prefabs/BuildingA_SDTS_2_01_Part01.prefab";
            var east = EnvironmentCellBinding.Read("map_00_01", cell => Part(cell, shore));
            EnvironmentCellBinding.Read("map_11_00", cell =>
            {
                var lab = Part(cell, headquarters);
                var wreck = Part(cell, hull);
                var shift = WorldTileReference.At(11, 0).Minimum - WorldTileReference.At(6, 5).Minimum;
                var expectedShip = FFOne.Tutorial.TutorialScenery.TransformPoint(flight.position);
                Assert.That(lab.position.x, Is.EqualTo(past.position.x + shift.x).Within(.002f));
                Assert.That(lab.position.z, Is.EqualTo(past.position.z + shift.z).Within(.002f));
                Assert.Less(Quaternion.Angle(lab.rotation, past.rotation), .1f);
                Assert.That(wreck.position.x, Is.EqualTo(expectedShip.x).Within(.002f));
                Assert.That(wreck.position.z, Is.EqualTo(expectedShip.z).Within(.002f));
                var expectedShore = FFOne.Tutorial.TutorialScenery.TransformPoint(east.position);
                var facade = AssetDatabase.LoadAssetAtPath<GameObject>(shore).GetComponentInChildren<MeshFilter>(true).sharedMesh;
                Assert.IsTrue(cell.GetComponentsInChildren<MeshFilter>(true).Any(filter => filter.sharedMesh == facade &&
                    Mathf.Abs(filter.transform.position.x - expectedShore.x) < .002f &&
                    Mathf.Abs(filter.transform.position.z - expectedShore.z) < .002f), "Eastern shore");
                return true;
            });
        }

        [Test]
        public void FloodedTechSquareBuildingsAndShipBreakTheSurfaceWithSolidGeometry()
        {
            EnvironmentCellBinding.Read("map_11_00", cell =>
            {
                var liquid = cell.GetComponentsInChildren<MeshCollider>().Single(c =>
                    c.gameObject.layer == SurfaceInfection.FusionMatterLayer);
                var level = liquid.transform.TransformPoint(liquid.sharedMesh.bounds.center).y;
                var range = cell.GetComponentInChildren<WorldObjectRange>();
                int visuals = 0, colliders = 0;
                foreach (Transform model in range.transform)
                {
                    var solid = model.GetComponentInChildren<MeshCollider>(true);
                    if (!solid) continue;
                    Assert.True(PrefabUtility.IsAnyPrefabInstanceRoot(model.gameObject), model.name);
                    Assert.True(solid.gameObject.activeInHierarchy && solid.enabled && !solid.isTrigger && !solid.convex, model.name);
                    Assert.True(solid.sharedMesh.HasPreBakeCollisionMesh(false), model.name);
                    Assert.True(CrossesSurface(solid.sharedMesh, solid.transform, level), model.name);
                    var parts = model.GetComponentsInChildren<MeshRenderer>(true);
                    Assert.True(parts.All(r => r.gameObject.activeInHierarchy && r.enabled && r.GetComponent<MeshFilter>().sharedMesh), model.name);
                    Assert.True(parts.Any(r => CrossesSurface(r.GetComponent<MeshFilter>().sharedMesh, r.transform, level)), model.name);
                    visuals += parts.Length;
                    colliders++;
                }
                Assert.AreEqual(FloodedSquareVisuals, visuals);
                Assert.AreEqual(FloodedSquareColliders, colliders);
                return true;
            });
        }

        static bool CrossesSurface(Mesh mesh, Transform placement, float level)
        {
            // A tilted mesh can have bounds on both sides while every triangle is submerged.
            var heights = mesh.vertices.Select(v => placement.TransformPoint(v).y - level).ToArray();
            var indices = mesh.triangles;
            for (int i = 0; i < indices.Length; i += 3)
            {
                float a = heights[indices[i]], b = heights[indices[i + 1]], c = heights[indices[i + 2]];
                if ((a < 0 || b < 0 || c < 0) && (a > 0 || b > 0 || c > 0)) return true;
            }
            return false;
        }

        [Test]
        public void CoordinateAddressesMatchEveryAuthoredCellAndAllBarrierMarkers()
        {
            int visuals = 0, colliders = 0, clips = 0, effects = 0, guidePortraits = 0;
            int water = 0, fusionMatter = 0, sidewalks = 0;
            var sidewalkTiles = new HashSet<string>();
            var checkedTiles = new HashSet<string>();
            var checkedTrees = new HashSet<string>();
            int trees = 0, near = 0;
            int movingTrees = 0;
            int panels = 0;
            EnvironmentCellBinding.ReadAll(cell =>
            {
                Assert.True(checkedTiles.Add(cell.name), cell.name);
                Assert.Greater(cell.rootCount, 1, cell.name);
                var terrain = NativeWorldColliderTests.AssertTerrain(cell);
                Assert.IsNull(terrain.transform.parent, cell.name);
                Assert.False(PrefabUtility.IsPartOfPrefabInstance(terrain), cell.name);
                var ambient = cell.GetComponentsInChildren<WorldAmbientEffect>(true);
                foreach (var emitter in ambient)
                {
                    Assert.IsNull(emitter.transform.parent, cell.name);
                    var graph = emitter.GetComponent<UnityEngine.VFX.VisualEffect>();
                    Assert.True(graph && graph.visualEffectAsset && !graph.enabled, cell.name);
                    using var serialized = new SerializedObject(emitter);
                    Assert.AreEqual(graph.visualEffectAsset.name == "InfectedSpores",
                        serialized.FindProperty("requireInfection").boolValue, cell.name);
                }
                Assert.True(WorldTileReference.TryParse(cell.name, out var grid), cell.name);
                Assert.True(WorldTileReference.Published(grid.x, grid.y), cell.name);
                var geometry = cell.GeometryCounts();
                Assert.AreEqual(geometry.colliders > 0, WorldTileReference.HasCollision(grid.x, grid.y), cell.name);
                visuals += geometry.visuals;
                colliders += geometry.colliders;
                var treeRoots = new HashSet<Transform>();
                foreach (var collider in cell.GetComponentsInChildren<MeshCollider>(true))
                {
                    if (collider.sharedMesh && collider.sharedMesh.name == "Sidewalk")
                    {
                        var mesh = collider.sharedMesh;
                        Assert.True(collider.enabled && !collider.isTrigger && !collider.convex, cell.name);
                        Assert.IsNull(collider.transform.parent, cell.name);
                        Assert.AreEqual(0, collider.gameObject.layer, cell.name);
                        Assert.AreSame(mesh, collider.GetComponent<MeshFilter>().sharedMesh, cell.name);
                        Assert.IsTrue(mesh.HasPreBakeCollisionMesh(false), cell.name);
                        Assert.IsEmpty(AssetDatabase.GetAssetPath(mesh), cell.name);
                        var materials = collider.GetComponent<MeshRenderer>().sharedMaterials;
                        Assert.AreEqual(mesh.subMeshCount, materials.Length, cell.name);
                        Assert.True(materials.All(material => material && material.mainTexture), cell.name);
                        Assert.AreEqual(mesh.vertexCount, mesh.uv.Length, cell.name);
                        sidewalkTiles.Add(cell.name);
                        sidewalks++;
                    }
                    if (collider.gameObject.layer == SurfaceInfection.WaterLayer) water++;
                    if (collider.gameObject.layer == SurfaceInfection.FusionMatterLayer) fusionMatter++;
                    if (!collider.TryGetComponent<MeshRenderer>(out _)) continue;
                    string path = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(collider.gameObject);
                    if (string.IsNullOrEmpty(path) || !path.StartsWith(CompleteTrees, System.StringComparison.Ordinal)) continue;
                    AssertTree(collider, path);
                    checkedTrees.Add(path);
                    Assert.IsTrue(treeRoots.Add(collider.transform), path);
                }
                trees += treeRoots.Count;
                foreach (var range in cell.GetComponentsInChildren<WorldObjectRange>(true))
                    foreach (Transform model in range.transform)
                        if (model.CompareTag("NearScenery")) near++;
                foreach (var platform in cell.GetComponentsInChildren<MovingWorldPlatform>(true))
                {
                    if (!platform.Models.Any(treeRoots.Contains)) continue;
                    Assert.AreEqual(1, platform.Models.Length, platform.name);
                    movingTrees++;
                }
                if (cell.name == "map_12_01")
                {
                    var position = new Vector3(6371.455f, -57.62765f, 863.3041f);
                    var tree = treeRoots.Single(t => Vector3.Distance(t.position, position) < .002f);
                    Assert.AreEqual(CompleteTrees + "Prefabs/Tree_02.prefab", PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(tree));
                }
                var barriers = cell.GetComponentsInChildren<WorldBarrierPanel>(true);
                var animations = cell.GetComponentsInChildren<WorldSceneAnimation>(true);
                clips += animations.Length;
                guidePortraits += animations.Count(a => a.Clip.name.StartsWith("GuideChanger", System.StringComparison.Ordinal));
                effects += barriers.Length + cell.GetComponentsInChildren<WorldSceneEffect>(true).Length;
                foreach (var panel in barriers)
                {
                    Assert.True(PrefabUtility.IsPartOfPrefabInstance(panel.Marker), cell.name);
                    Assert.That(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(panel.Marker.gameObject), Does.EndWith("/NoEntry.prefab"));
                    Assert.AreEqual(11, panel.Waves.Length);
                    panels++;
                }
            });
            Assert.That(checkedTiles, Has.Count.EqualTo(170));
            CollectionAssert.AreEquivalent(EnvironmentWorldWorkspace.TileIds(), checkedTiles);
            Assert.AreEqual(32, sidewalkTiles.Count);
            Assert.AreEqual(336, sidewalks);
            // The northern and western apartments use three and six solid assemblies.
            const int shoreVisuals = 9 + 18, shoreColliders = 3 + 6;
            // Existing additions in 07_08 and 08_07 include four double-sided fences.
            const int campAndPropsVisuals = 14 + 2, campAndPropsColliders = 10 + 2;
            Assert.AreEqual(144642 + sidewalks + FloodedSquareVisuals + shoreVisuals + campAndPropsVisuals, visuals);
            Assert.AreEqual(59476 + sidewalks + FloodedSquareColliders + shoreColliders + campAndPropsColliders, colliders);
            Assert.AreEqual(86, water);
            Assert.AreEqual(65, fusionMatter);
            Assert.AreEqual(5 * 4, guidePortraits);
            Assert.AreEqual(17865, clips - guidePortraits);
            Assert.AreEqual(3788, effects);
            Assert.AreEqual(260, checkedTrees.Count);
            Assert.AreEqual(7411, trees - movingTrees);
            Assert.AreEqual(107, near);
            Assert.AreEqual(24, movingTrees);
            Assert.AreEqual(799, panels);
        }

        [Test]
        public void PublicationValidatesDirectReferencesAndProtectsDirtyScenes()
        {
            const string tile = "map_98_97";
            string folder = EnvironmentWorldWorkspace.Folder(tile);
            string path = EnvironmentWorldWorkspace.ScenePath(tile);
            Assert.False(Directory.Exists(folder) || File.Exists(folder + ".meta"), "Fixture directory must be unused");
            Scene scene = default;
            try
            {
                EnvironmentWorldWorkspace.EnsureFolder(folder);
                // Open a saved copy so an unsaved untitled scene can stay open in the editor.
                File.Copy("Tools/Validation/Fixtures/AuthoredCell.unity", path);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                var target = scene.GetComponentsInChildren<Transform>(true).Single(t => t.name == "Hand placed marker");
                var board = ObjectFactory.CreateGameObject(scene, HideFlags.None, "Fixture billboard").AddComponent<WorldBillboard>();
                board.Models = new[] { target };
                Assert.True(EditorSceneManager.SaveScene(scene, path));
                Assert.True(EditorSceneManager.CloseScene(scene, true));

                WorldCellPublication.Prepare(tile);
                Assert.False(SceneManager.GetSceneByPath(path).IsValid());
                string published = EnvironmentWorldWorkspace.Hash(path);
                scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
                var cell = EnvironmentCellBinding.Validate(scene, tile);
                Assert.AreEqual(2, cell.rootCount);
                board = cell.GetComponentInChildren<WorldBillboard>(true);
                Assert.AreNotSame(board.transform.root, board.Models.Single().root);
                WorldCellPublication.Prepare(tile);
                Assert.AreEqual(published, EnvironmentWorldWorkspace.Hash(path));

                Assert.Throws<InvalidDataException>(() => EnvironmentCellBinding.Validate(scene, "map_98_96"));
                board.gameObject.SetActive(false);
                Assert.AreEqual(cell, EnvironmentCellBinding.Validate(scene, tile));
                board.Models.Single().root.gameObject.SetActive(false);
                Assert.Throws<InvalidDataException>(() => EnvironmentCellBinding.Validate(scene, tile));
                board.Models.Single().root.gameObject.SetActive(true);
                board.gameObject.SetActive(true);
                Object.DestroyImmediate(board.Models.Single().gameObject);
                EditorSceneManager.MarkSceneDirty(scene);
                Assert.Throws<System.InvalidOperationException>(() => WorldCellPublication.Prepare(tile));
                Assert.True(scene.isDirty);
                Assert.AreEqual(published, EnvironmentWorldWorkspace.Hash(path));
                Assert.True(EditorSceneManager.SaveScene(scene));
                var error = Assert.Throws<InvalidDataException>(() => WorldCellPublication.Prepare(tile));
                Assert.That(error.Message, Does.Contain("Fixture billboard"));
            }
            finally
            {
                if (scene.IsValid()) EditorSceneManager.CloseScene(scene, true);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        [Test]
        public void CartoonStoreHasAllSevenAnimatedParts()
        {
            EnvironmentCellBinding.Read("map_07_06", cell =>
            {
                var players = cell.GetComponentsInChildren<WorldSceneAnimation>(true);
                var animated = players.SelectMany(a => a.Visibility.Concat(a.Targets.SelectMany(t => t.Models)))
                    .Distinct().ToLookup(t => Path.GetFileName(PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(t)));
                foreach (int part in new[] { 26, 37, 36, 38, 8, 27, 11 })
                {
                    string prefab = $"CartoonStore_SBPG_01_Part{part:00}.prefab";
                    var models = animated[prefab].ToArray();
                    Assert.IsNotEmpty(models, prefab);
                    foreach (var model in models)
                        Assert.True(model.GetComponentInChildren<MeshRenderer>(true), prefab);
                }
                return true;
            });
        }
    }
}

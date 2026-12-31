using System;
using System.IO;
using System.Security.Cryptography;
using FFOne.Editor;
using UnityEditor;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class EnvironmentLibraryTests
    {
        [TestCase("Buildings/Industrial/NuclearPlant/Prefabs/Tree.prefab", "Buildings/Industrial")]
        [TestCase("Buildings/Residential/TreetopVillage/Prefabs/Treehouse.prefab", "Buildings/Residential")]
        [TestCase("Vegetation/Trees/Palm/Prefabs/Palm.prefab", "Vegetation/Trees")]
        [TestCase("Vegetation/Trees/Palm/Prefabs/Palm_Collider01.prefab", "Technical/Collision")]
        [TestCase("Technical/Collision/Box/Prefabs/Box.prefab", "Technical/Collision")]
        [TestCase("Structures/Columns/Pillar/Prefabs/Pillar.prefab", "Architecture/Columns")]
        [TestCase("Interactive/JumpPads/Pad/Prefabs/Pad.prefab", "Special/Interactive")]
        [TestCase("Effects/Barriers/Barrier/Prefabs/Barrier.prefab", "Technical/Effects")]
        [TestCase("Sky/Domes/Default/Prefabs/Sky.prefab", "Technical/Skydomes")]
        [TestCase("Unsorted/Prefabs/Tree.prefab", "Review/Unclassified")]
        public void LibraryCategoriesFollowThePrefabFolder(string path, string expected)
            => Assert.That(EnvironmentAssetRules.Classify("objects/test/model", "Assets/Environment/" + path), Is.EqualTo(expected));

        [TestCase("characters/mobs/mob_almonster/model")]
        [TestCase("characters/fusions/fusion_dexter/model")]
        [TestCase("characters/npcs/npc_dexter/model")]
        [TestCase("characters/player/hnpc/banker/model")]
        [TestCase("data/hnpc/catalog")]
        public void ServerActorsNeverEnterEnvironmentLibrary(string identity)
        {
            Assert.That(EnvironmentAssetRules.IsEnvironment(identity), Is.False);
            Assert.Throws<ArgumentException>(() => EnvironmentAssetRules.Classify(identity, "Assets/Environment/Buildings/Civic/Prop.prefab"));
        }

        static TerrainData SceneTerrain(string tile) => EnvironmentCellBinding.Read(tile,
            scene => NativeWorldColliderTests.AssertTerrain(scene).terrainData);

        [TestCase("map_12_01", 184, 147)]
        [TestCase("map_06_06", 220, 283)]
        [TestCase("map_04_04", 256, 257)]
        [TestCase("map_07_07", 196, 10)] // Grass
        [TestCase("map_06_06", 288, 190)] // Arboretum
        [TestCase("map_04_04", 380, 10)] // Natural ground
        public void TerrainPaintStopsAtTheSidewalkFace(string tile, int x, int z)
        {
            var data = SceneTerrain(tile);
            int width = data.alphamapWidth;
            var mask = new World.GroundControl.PaintCell[width * data.alphamapHeight];
            World.GroundControl.WriteRoadEdges(data, data.terrainLayers, mask);
            int row = Mathf.FloorToInt(z * data.alphamapHeight / data.size.z);
            int kerb = row * width + Mathf.RoundToInt(x * width / data.size.x);
            Assert.That(mask[kerb - 1].Edge, Is.Zero, "Paving must keep its own paint.");
            Assert.That(mask[kerb].Edge, Is.EqualTo(255), "Exposed terrain must not sample the paving across the kerb.");
            Assert.That(mask[kerb + 1].Edge, Is.Zero, "Keep ordinary filtering away from the kerb.");
        }

        [TestCase("map_12_01", 402, 339, 200)] // Asphalt and paving are in different passes.
        [TestCase("map_12_01", 404, 339, 255)] // Clean asphalt borders a mixed cell.
        [TestCase("map_12_01", 456, 243, 163)] // Three passes share the corner.
        [TestCase("map_07_07", 422, 143, 128)] // Almost half paving on the road.
        [TestCase("map_06_06", 460, 409, 166)] // Grass and road.
        [TestCase("map_04_04", 380, 237, 229)] // Two natural layers.
        public void ExposedPaintRetainsTheCombinedWeightOfAllNonPavingLayers(string tile, int x, int z, int expected)
        {
            var data = SceneTerrain(tile);
            int width = data.alphamapWidth;
            var mask = new World.GroundControl.PaintCell[width * data.alphamapHeight];
            World.GroundControl.WriteRoadEdges(data, data.terrainLayers, mask);
            var cell = mask[Mathf.FloorToInt(z * data.alphamapHeight / data.size.z) * width +
                Mathf.FloorToInt(x * width / data.size.x)];
            Assert.AreEqual(255, cell.Edge);
            Assert.AreEqual(expected, cell.Ground);
        }

        [Test]
        public void StreetAndKerbsAtTheSuburbsStoreAreClean()
        {
            EnvironmentCellBinding.Read("map_07_07", scene =>
            {
                var terrain = NativeWorldColliderTests.AssertTerrain(scene);
                var surface = new World.SurfaceInfection(terrain, terrain.GetComponent<TerrainCollider>());
                var point = World.WorldCoordinates.FromServer(390034, 371673, -5956);
                Assert.False(World.WorldAmbientEffect.LargeInfectedArea(surface, point));
                for (int z = 66; z < 72; z++)
                for (int x = 144; x < 164; x++)
                    Assert.False(surface.Painted(terrain.GetPosition() + new Vector3(x * 2 + 1, 0, z * 2 + 1)), $"{x}, {z}");
                Assert.True(surface.Painted(terrain.GetPosition() + new Vector3(317, 0, 111)));
                return true;
            });
        }

        [Test]
        public void VolcanoGlassDrawsAfterItsFrameWithoutOccludingObjectsBelow()
        {
            const string folder = "Assets/Environment/Structures/Windows/PlaneGlass/Materials/";
            var glass = AssetDatabase.LoadAssetAtPath<Material>(folder + "PlaneGlass_ArboretumPavilion101.mat");
            var frame = AssetDatabase.LoadAssetAtPath<Material>(folder + "PlaneGlass_01.mat");
            Assert.That(glass.GetFloat("_ZWrite"), Is.Zero);
            Assert.That(frame.GetFloat("_ZWrite"), Is.EqualTo(1f));
            Assert.That(glass.renderQueue, Is.GreaterThan(frame.renderQueue));
        }

        [Test]
        public void GroundAndActorsSupportMainLightShadows()
        {
            var pipeline = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset>(
                "Assets/World/Settings/RenderPipeline.asset");
            Assert.That(pipeline.supportsMainLightShadows && pipeline.supportsSoftShadows, Is.True);
            var ground = AssetDatabase.LoadAssetAtPath<Material>("Assets/World/Settings/Terrain.mat");
            Assert.That(ground.enableInstancing, Is.True);
            Assert.That(ground.shader.name, Is.EqualTo("FFOne/Ground"));
            foreach (string name in new[] { "Ground", "GroundAdd", "GroundBase", "NativeWorld", "NativeToon", "Pavement" })
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>($"Assets/Rendering/Shaders/{name}.shader");
                Assert.That(shader, Is.Not.Null, name);
                Assert.That(ShaderUtil.ShaderHasError(shader), Is.False, name);
                var material = new Material(shader);
                try
                {
                    if (name != "GroundAdd") Assert.That(material.FindPass("ShadowCaster"), Is.GreaterThanOrEqualTo(0), name);
                    if (name is "Ground" or "GroundAdd")
                        Assert.That(material.HasProperty("_RoadEdges"), Is.True, name);
                }
                finally { UnityEngine.Object.DestroyImmediate(material); }
            }
        }

        [TestCase("TileBlockStone_1_01", "4x4")]
        [TestCase("TileBlockStone_6_01", "2x2")]
        [TestCase("TileBlockStone101D", "4x4")]
        [TestCase("SurfaceF_05_1", "2x2")]
        [TestCase("SurfaceF_05D", "2x2")]
        public void PavementAndTerrainShareLinearHeightAndDepth(string surface, string size)
        {
            const string root = "Assets/Environment/";
            var material = AssetDatabase.LoadAssetAtPath<Material>($"{root}Infrastructure/Roads/Sidewalks/{surface}.mat");
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>($"{root}Terrain/Layers/{surface}_{size}.terrainlayer");
            Assert.AreEqual("FFOne/Pavement", material.shader.name);
            Assert.AreEqual(layer.diffuseTexture, material.mainTexture);
            Assert.IsNotNull(layer.maskMapTexture);
            Assert.AreEqual(layer.maskMapTexture, material.GetTexture("_ParallaxMap"));
            Assert.IsFalse(layer.maskMapTexture.isDataSRGB);
            Assert.Greater(layer.maskMapTexture.mipmapCount, 1);
            Assert.AreEqual(TextureWrapMode.Repeat, layer.maskMapTexture.wrapMode);
            Assert.AreEqual(.5f, layer.maskMapRemapMin.z);
            float depth = layer.maskMapRemapMax.z - layer.maskMapRemapMin.z;
            Assert.Greater(depth, 0);
            Assert.AreEqual(depth, material.GetFloat("_Parallax"), 1e-7f);
        }

        [TestCase("GroundTile_Wilds_01_8x8", true)]
        [TestCase("RockTile_Wilds_03_16x16", true)]
        [TestCase("TileSoil_01_8x8", true)]
        [TestCase("GrassTile_Wilds_01_8x8", true)]
        [TestCase("Tile_Wilds_14_4x4", true)]
        [TestCase("TileGrass_01_20x20", true)]
        [TestCase("ArboretumTile_SDAT_06_8x8", true)]
        [TestCase("Naturetile_Wilds_05_8x8", true)]
        [TestCase("Tfnaturetile_Wilds_02_4x4", true)]
        [TestCase("Ttop_Wilds_01_2x2", true)]
        [TestCase("Tile_08_4x4", true)]
        [TestCase("Tile_Wilds_13_1_8x8", false)]
        [TestCase("TileRoadBasic_02_4x4", false)]
        [TestCase("PoisonTile_02_16x16", false)]
        public void OnlyNaturalGroundLayersUseRandomUv(string name, bool expected)
        {
            var layer = AssetDatabase.LoadAssetAtPath<TerrainLayer>($"Assets/Environment/Terrain/Layers/{name}.terrainlayer");
            Assert.That(layer, Is.Not.Null);
            Assert.That(!layer.maskMapTexture && layer.maskMapRemapMin.z > .5f, Is.EqualTo(expected));
        }

        [Test]
        public void TerrainBillboardUsesTheWorldShaderAndTutorialGrassTextures()
        {
            var shader = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.terrainDetailGrassBillboardShader;
            Assert.That(shader, Is.EqualTo(AssetDatabase.LoadAssetAtPath<Shader>("Assets/Rendering/Shaders/WorldTerrainBillboard.shader")));
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False);
            var data = SceneTerrain("map_01_01");
            var grass = Array.FindAll(data.detailPrototypes, prototype => prototype.renderMode == DetailRenderMode.GrassBillboard);
            Assert.That(grass, Is.Not.Empty);
            foreach (var prototype in grass)
                Assert.That(prototype.prototypeTexture, Is.Not.Null);
        }

        [TestCase(0, 36, "54b99017b0afa704122d60f2bba53ea704590ebe139e3dee827cfc81704a5571")]
        [TestCase(1, 69, "a9617dbc1920f358a2fcf59f01caf450ea8b3bb0c98720d7a8cb426f3c681ad2")]
        [TestCase(2, 36, "4d32a37f9cad3d2a36018be5cc427781bf7ac8bc6534428ef978328209c699b4")]
        public void SavedTerrainDetailsPreserveDensityRowsAndCounts(int layer, int total, string expected)
        {
            var data = SceneTerrain("map_02_03");
            int width = data.detailWidth, height = data.detailHeight;
            Assert.AreEqual(512, width);
            Assert.AreEqual(512, height);
            var actual = data.GetDetailLayer(0, 0, width, height, layer);
            // The authored masks ran from the first terrain Z row to the last.
            // Hash every cell in that order so a transpose or flip also fails.
            var rows = new byte[height * width];
            int count = 0;
            for (int z = 0; z < height; z++)
            for (int x = 0; x < width; x++)
            {
                rows[z * width + x] = checked((byte)actual[z, x]);
                count += actual[z, x];
            }
            Assert.That(count, Is.EqualTo(total));
            using var sha = SHA256.Create();
            Assert.That(BitConverter.ToString(sha.ComputeHash(rows)).Replace("-", "").ToLowerInvariant(), Is.EqualTo(expected));
        }

        [Test]
        public void LibraryNamesAndCategoriesFollowTheSavedPrefabIdentities()
        {
            var library = EnvironmentLibraryBuilder.Load();
            Assert.That(library.Entries, Is.Not.Empty);
            var paths = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in library.Entries)
            {
                string path = AssetDatabase.GUIDToAssetPath(entry.PrefabGuid);
                Assert.That(path, Does.StartWith("Assets/Environment/"), entry.Identity);
                Assert.That(entry.Name, Is.EqualTo(Path.GetFileNameWithoutExtension(path)), entry.Identity);
                if (!entry.ManuallyClassified)
                    Assert.That(entry.Category, Is.EqualTo(EnvironmentAssetRules.Classify(entry.Identity, path)), entry.Identity);
                if (paths.TryGetValue(path, out var guid)) Assert.That(guid, Is.EqualTo(entry.PrefabGuid), path);
                else paths.Add(path, entry.PrefabGuid);
            }
        }
        [Test]
        public void TreePositionHeightYawAndScaleSurviveWithoutSurfaceSnapping()
        {
            var root = new GameObject("terrain-test"); var data = new TerrainData { heightmapResolution = 33, size = new Vector3(512, 600, 512) };
            try
            {
                var terrain = root.AddComponent<Terrain>(); terrain.terrainData = data; root.transform.position = new Vector3(1024, -300, 1536);
                var position = new Vector3(1100, -12, 1700); var rotation = Quaternion.Euler(0, 73, 0); var scale = new Vector3(1.5f, 2, 1.5f);
                Assert.That(TerrainTreeAuthoring.TryTransform(position, rotation, scale, terrain, out var tree), Is.True);
                Assert.That((root.transform.position + Vector3.Scale(tree.position, data.size) - position).magnitude, Is.LessThan(.0002f));
                Assert.That(tree.rotation * Mathf.Rad2Deg, Is.EqualTo(73).Within(.001));
                Assert.That(tree.widthScale, Is.EqualTo(1.5f)); Assert.That(tree.heightScale, Is.EqualTo(2));
                Assert.That(TerrainTreeAuthoring.TryTransform(position, Quaternion.Euler(20, 73, 0), scale, terrain, out _), Is.False);
                Assert.That(TerrainTreeAuthoring.TryTransform(position, rotation, new Vector3(1, 2, 3), terrain, out _), Is.False);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); UnityEngine.Object.DestroyImmediate(data); }
        }
    }
}

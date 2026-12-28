using System;
using System.IO;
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
        [Test]
        public void TerrainBillboardUsesTheWorldShaderAndTutorialGrassTextures()
        {
            var shader = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.terrainDetailGrassBillboardShader;
            Assert.That(shader, Is.EqualTo(AssetDatabase.LoadAssetAtPath<Shader>("Assets/Rendering/Shaders/WorldTerrainBillboard.shader")));
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False);
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>("Assets/World/Tiles/map_01_01/Terrain/Vegetation.asset");
            var grass = Array.FindAll(data.detailPrototypes, prototype => prototype.renderMode == DetailRenderMode.GrassBillboard);
            Assert.That(grass, Is.Not.Empty);
            foreach (var prototype in grass)
                Assert.That(prototype.prototypeTexture, Is.Not.Null);
        }

        [TestCase(0, 36)]
        [TestCase(1, 69)]
        [TestCase(2, 36)]
        public void SavedTerrainDetailsPreserveDensityRowsAndCounts(int layer, int total)
        {
            var data = AssetDatabase.LoadAssetAtPath<TerrainData>(AssetDatabase.GUIDToAssetPath("61aae195cdaec914d87f0f09613c5126"));
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                string path = EnvironmentWorldWorkspace.Folder("map_02_03") + $"/Textures/Density_{layer:00}.png";
                Assert.That(texture.LoadImage(File.ReadAllBytes(path)), Is.True);
                Assert.That(texture.width, Is.EqualTo(data.detailWidth));
                Assert.That(texture.height, Is.EqualTo(data.detailHeight));
                var actual = data.GetDetailLayer(0, 0, data.detailWidth, data.detailHeight, layer);
                var pixels = texture.GetPixels32();
                int count = 0;
                for (int z = 0; z < data.detailHeight; z++)
                    for (int x = 0; x < data.detailWidth; x++)
                    {
                        int expected = pixels[(data.detailHeight - 1 - z) * data.detailWidth + x].r;
                        if (actual[z, x] != expected) Assert.Fail($"Unexpected density at {x}, {z} in layer {layer}");
                        count += actual[z, x];
                    }
                Assert.That(count, Is.EqualTo(total));
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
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

using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Editor;
using FFOne.Tutorial;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldNeighborWaterTests
    {
        static bool WaterLabel(string key) =>
            key.StartsWith("map/tiles/", StringComparison.Ordinal) && key.EndsWith("/water", StringComparison.Ordinal);

        [Test]
        public void WaterLabelsMatchTheEditablePrefabsInEachScene()
        {
            var settings = AddressableAssetSettingsDefaultObject.Settings;
            var group = settings.FindGroup("Environment-Water");
            Assert.That(group.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog, Is.True);

            // Select the original surface addresses independently of the new labels.
            var surfaces = group.entries
                .Where(e => e.address.StartsWith("Environment/Water/Surfaces/ffpoison/", StringComparison.Ordinal) &&
                            e.address.EndsWith("/model", StringComparison.Ordinal))
                .ToDictionary(e => e.AssetPath);
            Assert.That(surfaces.Count, Is.EqualTo(141));
            var expected = new HashSet<string>();
            var seen = new HashSet<string>();
            foreach (string id in EnvironmentWorldWorkspace.AuthoredTileIds())
            {
                Assert.That(WorldTileReference.TryParse(id, out var grid), Is.True);
                string key = WorldNeighborWater.WaterAddress(grid.x, grid.y);
                Assert.That(key, Is.EqualTo($"map/tiles/{id}/water"));
                string scene = EnvironmentWorldWorkspace.ScenePath(id);
                var paths = AssetDatabase.GetDependencies(scene, false).Where(surfaces.ContainsKey).ToArray();
                Assert.That(paths.Length, Is.LessThanOrEqualTo(2), id);
                foreach (string path in paths)
                {
                    Assert.That(seen.Add(path), Is.True, path);
                    Assert.That(path, Does.EndWith(".prefab"));
                    Assert.That(surfaces[path].labels.Where(WaterLabel), Is.EquivalentTo(new[] { key }), path);
                    expected.Add(key);
                }
            }
            Assert.That(seen, Is.EquivalentTo(surfaces.Keys));
            Assert.That(expected.Count, Is.EqualTo(126));
            Assert.That(settings.GetLabels().Where(WaterLabel), Is.EquivalentTo(expected));
            Assert.That(group.entries.Where(e => e.labels.Any(WaterLabel)).Select(e => e.AssetPath),
                Is.EquivalentTo(seen));
        }

        [TestCase(0, 12)]
        [TestCase(1, 11)]
        [TestCase(2, 10)]
        public void TemporaryWaterJoinsTheTwoAuthoredShores(int sourceX, int futureX)
        {
            var south = Shore(sourceX, true);
            var north = Shore(futureX, false);
            string key = WorldNeighborWater.WaterAddress(sourceX, 0, tutorial: true);
            var group = AddressableAssetSettingsDefaultObject.Settings.FindGroup("Environment-Water");
            string path = group.entries.Single(e => e.labels.Contains(key)).AssetPath;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var instance = UnityEngine.Object.Instantiate(prefab);
            try
            {
                instance.transform.position = new Vector3(sourceX * WorldTileReference.Size, 0, 0);
                WorldModelBasis.ApplySource(instance);
                WorldNeighborWater.PlaceTutorialWater(instance.transform, 0);

                Assert.IsEmpty(instance.GetComponentsInChildren<Collider>(true), "The temporary sea must not add a floor.");
                var filter = instance.GetComponentInChildren<MeshFilter>();
                Assert.AreSame(prefab.GetComponentInChildren<MeshFilter>().sharedMesh, filter.sharedMesh);
                Assert.AreEqual("FFOne/NativeWater", filter.GetComponent<MeshRenderer>().sharedMaterial.shader.name);
                var points = filter.sharedMesh.vertices.Select(p => filter.transform.TransformPoint(p)).ToArray();
                foreach (float x in new[] { south.Min(p => p.x), south.Max(p => p.x) })
                {
                    AssertCorner(new Vector3(x, south.Min(p => p.y), south[0].z));
                    AssertCorner(new Vector3(x, north.Min(p => p.y), north[0].z));
                }

                // Check the whole projected strip, including the otherwise empty north-east corner.
                double area = 0;
                var indices = filter.sharedMesh.triangles;
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var a = points[indices[i]];
                    area += Math.Abs(Vector3.Cross(points[indices[i + 1]] - a, points[indices[i + 2]] - a).y) * .5;
                }
                Assert.That(area, Is.EqualTo(WorldTileReference.Size * (north[0].z - south[0].z)).Within(.25));

                void AssertCorner(Vector3 corner) =>
                    Assert.That(points.Min(p => Vector3.Distance(p, corner)), Is.LessThan(.002f), corner.ToString());
            }
            finally { UnityEngine.Object.DestroyImmediate(instance); }
        }

        static Vector3[] Shore(int x, bool tutorial)
        {
            const int size = WorldTileReference.Size;
            return EnvironmentCellBinding.Read(WorldTileReference.IdAt(x, 1), scene =>
            {
                var surface = scene.GetComponentsInChildren<WaterShape>().Single(shape =>
                    shape.SurfaceCollider && shape.SurfaceCollider.gameObject.layer == SurfaceInfection.FusionMatterLayer);
                var visual = surface.GetComponent<MeshFilter>();
                var collider = surface.SurfaceCollider;
                Vector3[] Edge(Mesh mesh, Transform host) => mesh.vertices.Select(p => host.TransformPoint(p))
                    .Where(p => Mathf.Abs(p.z - size) < .001f)
                    .Select(p => tutorial ? TutorialScenery.TransformPoint(p) : p).ToArray();

                var bank = Edge(collider.sharedMesh, collider.transform);
                var water = Edge(visual.sharedMesh, visual.transform);
                foreach (var edge in new[] { bank, water })
                {
                    Assert.IsNotEmpty(edge, scene.name);
                    Assert.That(edge.Max(p => p.x) - edge.Min(p => p.x), Is.EqualTo(size).Within(.001f));
                    // The Grove mesh has small crests along its otherwise level southern edge.
                    Assert.That(edge.Max(p => p.y) - edge.Min(p => p.y), Is.LessThan(.251f));
                }
                Assert.That(water.Min(p => p.y), Is.EqualTo(bank.Min(p => p.y)).Within(.001f));
                return bank;
            });
        }

        [Test]
        public void WaterRespectsGridDistrictTutorialAndInstanceBoundaries()
        {
            var root = new GameObject("Water bounds");
            try
            {
                var stream = root.AddComponent<WorldStreamer>();
                stream.Anchor = new Vector3(6374, 0, 668);
                stream.NeighborhoodOnly = true;
                LifecycleTest.Invoke(stream, "Awake");
                Assert.That(stream.AllowsWater(11, 0), Is.True);
                Assert.That(stream.AllowsWater(13, 2), Is.True);
                Assert.That(stream.AllowsWater(10, 0), Is.False);
                Assert.That(stream.AllowsWater(12, 3), Is.False);

                stream.NeighborhoodOnly = false;
                Assert.That(stream.AllowsWater(-1, 0), Is.False);
                Assert.That(stream.AllowsWater(0, WorldTileReference.GridSize), Is.False);
                for (int x = 0; x < 3; x++)
                for (int z = 0; z < 3; z++)
                    Assert.False(stream.AllowsWater(x, z), WorldTileReference.IdAt(x, z));
                Assert.That(stream.AllowsWater(11, 0), Is.True);
                stream.Tutorial = true;
                Assert.That(stream.AllowsWater(11, 0), Is.False);
                Assert.That(stream.AllowsWater(10, 0), Is.False);
                Assert.That(stream.AllowsWater(12, 0), Is.False);
                for (int x = 0; x < 3; x++)
                for (int z = 0; z < 3; z++)
                    Assert.AreEqual(x != 1 || z != 1, stream.AllowsWater(x, z), WorldTileReference.IdAt(x, z));
                stream.Tutorial = false;
                stream.MapNumber = 1;
                Assert.That(stream.AllowsWater(0, 1), Is.False);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }
    }
}

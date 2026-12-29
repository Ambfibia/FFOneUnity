using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Editor;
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
                Assert.That(stream.AllowsWater(1, 1), Is.True);
                stream.Tutorial = true;
                Assert.That(stream.AllowsWater(1, 1), Is.False);
                Assert.That(stream.AllowsWater(0, 1), Is.True);
                stream.Tutorial = false;
                stream.MapNumber = 1;
                Assert.That(stream.AllowsWater(0, 1), Is.False);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }
    }
}

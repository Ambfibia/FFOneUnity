using System.Collections.Generic;
using System.IO;
using System.Linq;
using FFOne.Editor;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldBoundaryRepairTests
    {
        [Test]
        public void RepairChangesOnlyReviewedVerticesAndKeepsSharedSources()
        {
            var receipt=JObject.Parse(File.ReadAllText("Tools/ContentMigration/world-boundary-applied.json"));
            var plan=JObject.Parse(File.ReadAllText("Tools/ContentMigration/world-boundary-repair-plan.json"));
            Assert.That(receipt.Count,Is.EqualTo(8));
            foreach(var cell in receipt.Properties())
            {
                string originalPath=FFOne.Content.ContentPaths.Resolve((string)cell.Value["originalMesh"]);
                var original=AssetDatabase.LoadAssetAtPath<Mesh>(originalPath);
                var repaired=AssetDatabase.LoadAssetAtPath<Mesh>(AssetDatabase.GUIDToAssetPath((string)cell.Value["meshGuid"]));
                Assert.That(EnvironmentWorldWorkspace.Hash(originalPath),Is.EqualTo((string)cell.Value["originalHash"]));
                Assert.That(repaired.triangles,Is.EqualTo(original.triangles));Assert.That(repaired.uv,Is.EqualTo(original.uv));
                var expected=plan["cells"][cell.Name]["changes"].Select(v=>(int)v["index"]).ToArray();
                var a=original.vertices;var b=repaired.vertices;
                Assert.That(Enumerable.Range(0,a.Length).Where(i=>a[i]!=b[i]).ToArray(),Is.EquivalentTo(expected));
                foreach(int i in expected){Assert.That(a[i].x,Is.EqualTo(b[i].x));Assert.That(a[i].z,Is.EqualTo(b[i].z));}
            }
        }
        [Test]
        public void OpeningReviewedCellsPreservesAdoptedScenes()
        {
            var receipt=JObject.Parse(File.ReadAllText("Tools/ContentMigration/world-boundary-applied.json"));
            var hashes=receipt.Properties().ToDictionary(c=>c.Name,c=>EnvironmentWorldWorkspace.Hash(EnvironmentWorldWorkspace.ScenePath(c.Name)));
            var boundary = new List<Vector3>();
            foreach (var entry in receipt.Properties())
            {
                EnvironmentCellBinding.Read(entry.Name, scene =>
                {
                    var terrain = NativeWorldColliderTests.AssertTerrain(scene);
                    var data = terrain.terrainData;
                    string path = AssetDatabase.GUIDToAssetPath((string)entry.Value["meshGuid"]);
                    var surface = AssetDatabase.LoadAssetAtPath<Mesh>(path);
                    Assert.True(surface, entry.Name);
                    var spacing = data.heightmapScale;
                    var size = data.size;
                    var origin = terrain.transform;
                    int count = 0;
                    // The receipt covers the seams. Saved collision surfaces can already
                    // differ from the repair mesh in the interior of a tile.
                    foreach (var vertex in surface.vertices)
                    {
                        if (vertex.x != 0 && vertex.x != size.x && vertex.z != 0 && vertex.z != size.z)
                            continue;
                        int x = Mathf.RoundToInt(vertex.x / spacing.x);
                        int z = Mathf.RoundToInt(vertex.z / spacing.z);
                        float y = data.GetHeight(x, z);
                        Assert.That(y, Is.EqualTo(vertex.y).Within(size.y / 32767f), $"{entry.Name} [{x}, {z}]");
                        boundary.Add(origin.TransformPoint(x * spacing.x, y, z * spacing.z));
                        count++;
                    }
                    Assert.AreEqual(512, count, entry.Name);
                    return true;
                });
            }
            var plan = JObject.Parse(File.ReadAllText("Tools/ContentMigration/world-boundary-repair-plan.json"));
            foreach (var point in plan["points"])
            {
                var heights = boundary.Where(v => Mathf.Abs(v.x - (float)point["x"]) < .001f &&
                    Mathf.Abs(v.z - (float)point["z"]) < .001f).Select(v => v.y).ToArray();
                Assert.That(heights.Length, Is.GreaterThanOrEqualTo(2));
                Assert.That(heights.Max() - heights.Min(), Is.LessThan(.0001f));
                Assert.That(heights[0], Is.EqualTo((float)point["height"]).Within(600f / 32767f));
            }
            foreach(var pair in hashes)Assert.That(EnvironmentWorldWorkspace.Hash(EnvironmentWorldWorkspace.ScenePath(pair.Key)),Is.EqualTo(pair.Value));
        }
        [Test]
        public void ReviewedSharedCoordinatesNowHaveOneHeight()
        {
            var plan=JObject.Parse(File.ReadAllText("Tools/ContentMigration/world-boundary-repair-plan.json"));
            var after=JObject.Parse(File.ReadAllText("Tools/ContentMigration/world-boundary-surfaces-after.json"));
            foreach(var point in plan["points"])
            {
                var heights=after.Properties().SelectMany(c=>c.Value["boundary"])
                    .Where(v=>Mathf.Abs((float)v[1]-(float)point["x"])<.001f && Mathf.Abs((float)v[3]-(float)point["z"])<.001f)
                    .Select(v=>(float)v[2]).ToArray();
                Assert.That(heights.Length,Is.GreaterThanOrEqualTo(2));Assert.That(heights.Max()-heights.Min(),Is.LessThan(.0001f));
            }
        }
    }
}

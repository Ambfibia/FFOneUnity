using System;
using System.Collections.Generic;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class WaterTerrainToolsTests
    {
        static readonly Vector3 Origin = new Vector3(12000, -12, 12000);
        readonly List<Object> owned = new();
        WaterShape water;

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("Test water", typeof(MeshFilter), typeof(MeshRenderer));
            owned.Add(go);
            go.transform.position = Origin;
            water = go.AddComponent<WaterShape>();
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = owned.Count - 1; i >= 0; i--)
            {
                if (owned[i] is TerrainData) Undo.ClearUndo(owned[i]);
                Object.DestroyImmediate(owned[i]);
            }
            owned.Clear();
        }

        TerrainData AddTile(int offset, Func<int, int, float> metres)
        {
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(32, 32, 32) };
            owned.Add(data);
            var h = new float[33, 33];
            for (int z = 0; z < 33; z++)
            for (int x = 0; x < 33; x++)
                h[z, x] = metres(x + offset, z) / 32;
            data.SetHeights(0, 0, h);
            var go = Terrain.CreateTerrainGameObject(data);
            owned.Add(go);
            go.transform.position = Origin + Vector3.right * offset;
            return data;
        }

        [Test]
        public void FillCrossesTileEdgeButStopsAtDryBank()
        {
            float Height(int x, int z) => z >= 8 && z <= 14 &&
                ((x >= 28 && x <= 36) || (x >= 40 && x <= 42)) ? 4 : 28;
            AddTile(0, Height);
            AddTile(32, Height);
            water.Shape = WaterShape.Kind.Brush;
            water.CellSize = 1;
            water.transform.position = Origin + new Vector3(32, 8, 8);
            var seed = Origin + new Vector3(30.5f, 4, 10.5f);
            Assert.That(WaterTerrainTools.TryFill(water, seed, out var cells, out var error), Is.True, error);
            Assert.That(cells, Does.Contain(new Vector2Int(-3, 2)));
            Assert.That(cells, Does.Contain(new Vector2Int(3, 3)));
            CollectionAssert.DoesNotContain(cells, new Vector2Int(8, 3));
            Assert.That(new HashSet<Vector2Int>(cells).Count, Is.EqualTo(cells.Length));
            Assert.That(WaterTerrainTools.TryFill(water, Origin, out var dry, out _), Is.False);
            Assert.That(dry, Is.Empty);
        }

        [Test]
        public void OversizedBasinNeverReturnsAPartialFill()
        {
            AddTile(0, (_, _) => 2);
            water.Shape = WaterShape.Kind.Brush;
            water.CellSize = .1f;
            water.transform.position = Origin + Vector3.up * 8;
            var seed = Origin + new Vector3(16, 2, 16);
            Assert.That(WaterTerrainTools.TryFill(water, seed, out var cells, out var error), Is.False);
            Assert.That(error, Does.Contain("65 536"));
            Assert.That(cells, Is.Empty);
        }

        [Test]
        public void CarveInterpolatesRiverHeightBlendsBanksAndUndoesBothTilesTogether()
        {
            var west = AddTile(0, (x, z) => x == 31 && z == 16 ? 4 : 16);
            var east = AddTile(32, (_, _) => 16);
            water.Shape = WaterShape.Kind.River;
            water.Width = 4;
            water.transform.position = Origin + new Vector3(32, 13, 16);
            water.Points = new[] { new Vector3(0, 0, -8), new Vector3(0, -4, 8) };
            Assert.That(WaterTerrainTools.TryCarve(water, 2, 2, out var error), Is.True, error);
            Assert.That(west.GetHeight(32, 16), Is.EqualTo(9).Within(.01f));
            Assert.That(east.GetHeight(0, 16), Is.EqualTo(9).Within(.01f));
            Assert.That(west.GetHeight(31, 16), Is.EqualTo(4).Within(.01f));
            Assert.That(west.GetHeight(29, 16), Is.InRange(10f, 15f));
            Assert.That(west.GetHeight(27, 16), Is.EqualTo(16).Within(.01f));
            Undo.PerformUndo();
            Assert.That(west.GetHeight(32, 16), Is.EqualTo(16).Within(.01f));
            Assert.That(east.GetHeight(0, 16), Is.EqualTo(16).Within(.01f));
        }

        [Test]
        public void TraceProjectsFlowPastRockButIgnoresLiquidAndTriggers()
        {
            water.Shape = WaterShape.Kind.Waterfall;
            water.Points = new[] { Vector3.up * 8, Vector3.zero };
            AddObstacle(0);
            AddObstacle(3).gameObject.layer = SurfaceInfection.FusionMatterLayer;
            AddObstacle(5).isTrigger = true;
            AddObstacle(7);
            Assert.That(WaterTerrainTools.TryTraceFall(water, .25f, out var path, out var error), Is.True, error);
            Assert.That(path[0], Is.EqualTo(water.Points[0]));
            Assert.That(path[^1], Is.EqualTo(water.Points[1]));
            var middle = path[path.Length / 2];
            Assert.That(middle.y, Is.EqualTo(4).Within(.001f));
            Assert.That(middle.z, Is.EqualTo(1.25f).Within(.01f));
        }

        BoxCollider AddObstacle(float z)
        {
            var go = new GameObject("Test ledge");
            owned.Add(go);
            go.transform.position = Origin + new Vector3(0, 4, z);
            var box = go.AddComponent<BoxCollider>();
            box.size = new Vector3(12, 2, 2);
            return box;
        }
    }
}

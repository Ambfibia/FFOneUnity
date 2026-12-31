using System.IO;
using FFOne.Editor;
using FFOne.Tutorial;
using FFOne.World;
using FFOne.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldMapGeneratorTests
    {
        const int Pixels = 128;

        [Test]
        public void TutorialPreviewJoinsTheRotatedScenesFromWestToEast()
        {
            var (district, whole) = WorldMapGenerator.Preview("tutorial");
            var (west, left) = WorldMapGenerator.Preview("map_02_01");
            var (centre, middle) = WorldMapGenerator.Preview("map_01_01");
            var (east, right) = WorldMapGenerator.Preview("map_00_01");
            Assert.AreSame(district, centre);
            Assert.IsNotNull(district);
            Assert.AreSame(district, west);
            Assert.AreSame(district, east);
            Assert.AreEqual(WorldMapArt.TutorialUv(false), whole);
            Assert.AreEqual(new Rect(0, .125f, .25f, .125f), left);
            Assert.AreEqual(new Rect(.25f, .125f, .25f, .125f), middle);
            Assert.AreEqual(new Rect(.5f, .125f, .25f, .125f), right);
        }

        [Test]
        public void TutorialAndWorldHaveSeparateFootprints()
        {
            foreach (var path in new[] { WorldMapGenerator.Detail, WorldMapGenerator.Overview })
            {
                var atlas = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                try
                {
                    Assert.True(atlas.LoadImage(File.ReadAllBytes(path)));
                    var cells = atlas.GetPixels32();
                    for (int z = 0; z < 3 * Pixels; z++)
                    for (int x = 0; x < 3 * Pixels; x++)
                        if (cells[z * atlas.width + x].a != 0)
                            Assert.Fail($"Unexpected tutorial pixel in {path} at {x},{z}.");
                }
                finally { Object.DestroyImmediate(atlas); }
            }
            var (district, crop) = WorldMapGenerator.Preview("tutorial");
            Directory.CreateDirectory("Logs/WorldMap");
            WorldMapGeneratorWindow.Export(district, crop, "Logs/WorldMap/tutorial-region.png");
            var square = WorldMapArt.District;
            var center = TutorialController.ToWorld(768, 0, 768);
            var focus = Rect.NormalizedToPoint(crop, Rect.PointToNormalized(square, new Vector2(center.x, center.z)));
            var size = new Vector2(1024f / 2048, 704f / 4096);
            WorldMapGeneratorWindow.Export(district, new Rect(focus - size / 2, size), "Logs/WorldMap/tutorial.png");
        }

        [Test]
        public void TutorialStartAndDexTechAlignWithTheirRotatedMapPixels()
        {
            var square = WorldTileReference.At(TutorialScenery.SquareX, TutorialScenery.SquareZ);
            TutorialScenery.FitBounds(square);
            var district = WorldMapGenerator.Preview("tutorial").uv;
            var tile = WorldMapGenerator.Preview("map_01_01").uv;

            Vector2Int Pixel(Vector3 point)
            {
                var local = (point - square.Minimum) / WorldTileReference.Size;
                var uv = Rect.NormalizedToPoint(tile, new Vector2(local.x, local.z));
                var fraction = Rect.PointToNormalized(district, uv);
                var world = Rect.NormalizedToPoint(WorldMapArt.District, fraction);
                Assert.That(world.x, Is.EqualTo(point.x).Within(.001f));
                Assert.That(world.y, Is.EqualTo(point.z).Within(.001f));
                return Vector2Int.FloorToInt(uv * new Vector2(512, 1024));
            }

            // The authored start and DexTech facade occupy (8,35) and (95,50) at four metres per pixel.
            Assert.AreEqual(new Vector2Int(247, 220), Pixel(TutorialController.StartPosition));
            Assert.AreEqual(new Vector2Int(160, 205), Pixel(new Vector3(5712.236f, -50.4f, 192.5308f)));
        }

        [Test]
        public void RotatedWaterfallAndTowerAgreeWithThePastIndependentlyOfTheGridSeam()
        {
            // These are survey points independent of the DexTech facade used for placement.
            Vector2[] Positions(string tile) => EnvironmentCellBinding.Read(tile, scene =>
                System.Array.ConvertAll(scene.GetComponentsInChildren<Transform>(true),
                    part => new Vector2(part.position.x, part.position.z)));

            var tutorial = Positions("map_01_01");
            var past = Positions("map_06_05");
            var shift = WorldTileReference.At(11, 0).Minimum - WorldTileReference.At(6, 5).Minimum;
            foreach (var anchor in new[] { new Vector2(871.5448f, 682.08136f), new Vector2(868.64124f, 722.97876f) })
            {
                Assert.IsTrue(System.Array.Exists(tutorial, point => Vector2.Distance(point, anchor) < .002f), anchor.ToString());
                var target = TutorialController.ToWorld(anchor.x, 0, anchor.y) - shift;
                var expected = new Vector2(target.x, target.z);
                Assert.IsTrue(System.Array.Exists(past, point => Vector2.Distance(point, expected) < .002f), expected.ToString());
            }
        }

        [Test]
        public void TutorialSeaHasOneGridLineAtZeroAndNoPaintedLandOverTheFormerLair()
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.True(texture.LoadImage(File.ReadAllBytes(WorldMapGenerator.TutorialArt)));
                var atlas = texture.GetPixels32();
                var palette = new WorldMapPalette(WorldMapPalette.Region.Future);
                var first = Vector2Int.RoundToInt(WorldMapArt.District.min / 4);
                foreach (var point in new[] { new Vector2Int(5300, 0), new Vector2Int(5300, 32),
                    new Vector2Int(5300, -36), new Vector2Int(5964, -72), new Vector2Int(6016, -92) })
                {
                    var world = point / 4;
                    var pixel = world - first;
                    // Sample the original sea outside its inset border at row eight.
                    int row = world.y < 0 ? -1 - world.y : world.y;
                    if (row == 8) row++;
                    var sea = palette.Detail[row * Pixels * WorldTileReference.GridSize + world.x];
                    var expected = world.y == 0 ? WorldMapGenerator.Lighten(sea) : sea;
                    int index = pixel.y * texture.width + pixel.x;
                    Assert.AreEqual(expected, atlas[index], point.ToString());
                    Assert.AreEqual(expected, atlas[index + atlas.Length / 2], point.ToString());
                }
            }
            finally { Object.DestroyImmediate(texture); }
        }

        [TestCase(1, 0, true)]
        [TestCase(0, 1, true)]
        [TestCase(1, 1, true)]
        [TestCase(2, 1, true)]
        [TestCase(11, 1, false)]
        [TestCase(12, 0, false)]
        public void SavedMapLayersMatchTheAuthoredScene(int x, int z, bool rotated)
        {
            var cell = WorldTileReference.At(x, z);
            var (detail, overview) = EnvironmentCellBinding.Read(cell.Id, scene => WorldMapTileRenderer.Render(scene, cell));
            var (texture, uv) = WorldMapGenerator.Preview(cell.Id);
            Assert.IsNotNull(texture, cell.Id);
            string path = AssetDatabase.GetAssetPath(texture);
            AssertTile(path, uv, detail, rotated);

            // Tutorial overview occupies the upper half of the same PNG.
            if (rotated) uv.y += .5f;
            else path = WorldMapGenerator.Overview;
            AssertTile(path, uv, overview, rotated);
        }

        static void AssertTile(string path, Rect uv, Color32[] source, bool rotated)
        {
            Assert.AreEqual(Pixels * Pixels, source.Length);
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.IsTrue(image.LoadImage(File.ReadAllBytes(path)), path);
                Assert.AreEqual(Pixels, uv.width * image.width, path);
                Assert.AreEqual(Pixels, uv.height * image.height, path);
                int left = Mathf.RoundToInt(uv.x * image.width);
                int bottom = Mathf.RoundToInt(uv.y * image.height);
                var saved = image.GetPixels32();
                // The world atlas adds grid lines along the first row and column.
                for (int row = 1; row < Pixels; row++)
                for (int col = 1; col < Pixels; col++)
                {
                    int index = row * Pixels + col;
                    var expected = source[rotated ? source.Length - 1 - index : index];
                    var actual = saved[(bottom + row) * image.width + left + col];
                    if (!expected.Equals(actual))
                        Assert.Fail($"{path} at ({left + col}, {bottom + row}): expected {expected}, found {actual}.");
                }
            }
            finally { Object.DestroyImmediate(image); }
        }
    }
}

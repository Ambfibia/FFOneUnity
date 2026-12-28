using FFOne.Content;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class GameplayAdminMapTests
    {
        [Test]
        public void AdminMapClicksMatchWorldMapMarkersAcrossRegionsAndZoomLevels()
        {
            var draw = new Rect(3, 5, 290, 290);
            foreach (int region in new[] { RetrobutionMapLayout.Overworld, RetrobutionMapLayout.Dark, RetrobutionMapLayout.Future })
            {
                var bounds = RetrobutionMapLayout.Bounds(region);
                Check(bounds);
                for (int step = RetrobutionMapLayout.InitialStep(region); step <= RetrobutionMapLayout.MaxStep; step++)
                    Check(RetrobutionMapLayout.Camera(region, step, bounds.center));
            }

            void Check(Rect uv)
            {
                var position = new Vector3((uv.x + uv.width * .75f) * 8192, 0, (uv.y + uv.height * .25f) * 8192);
                var marker = RetrobutionMapLayout.Marker(position, uv, draw) + new Vector2(8, 8);
                var point = GameplayAdminMap.WorldPoint(uv, draw, marker);
                Assert.That(point.x * 8192, Is.EqualTo(position.x).Within(.005f));
                Assert.That(point.y * 8192, Is.EqualTo(position.z).Within(.005f));
            }
        }

        [Test]
        public void AdminMapRejectsPlaceholderTutorialAndMissingCells()
        {
            var world = ContentAssets.Load<WorldCatalog>("World/Catalog");
            Assert.True(GameplayAdminMap.HasDestination(world, 375409, 448396));
            Assert.True(GameplayAdminMap.HasDestination(world, 631800, 192290));
            Assert.False(GameplayAdminMap.HasDestination(world, 1, 1));
            Assert.False(GameplayAdminMap.HasDestination(world, 68000, 64000));
            Assert.False(GameplayAdminMap.HasDestination(world, 819200, 409600));
            Assert.False(GameplayAdminMap.HasDestination(world, -100, 57200));
        }
    }
}

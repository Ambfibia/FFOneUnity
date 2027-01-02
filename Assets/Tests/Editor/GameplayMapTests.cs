using System.Collections.Generic;
using System.Linq;
using FFOne.Network;
using FFOne.Tutorial;
using FFOne.UI;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class GameplayMapTests
    {
        [Test]
        public void DisposingMapReleasesGeneratedWaypointTexturesAndPreservesSourceArt()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("Waypoint rendering requires a graphics device.");
            var original = FFWidgets.Texture("ui/en/world-map/markers/map_icon_02");
            Texture2D marker, otherColor;
            using (var ui = new GameplayUiController(new VisualElement(), GameplayUiValidationData.Session(), "en", null, null))
            {
                marker = ui.WaypointTexture(2, 0);
                otherColor = ui.WaypointTexture(2, 1);
                Assert.IsTrue(marker && otherColor);
                Assert.That(marker, Is.Not.SameAs(otherColor));
                Assert.That(ui.WaypointTexture(2, 0), Is.SameAs(marker));
                Assert.That(marker, Is.Not.SameAs(original));
            }
            Assert.IsFalse(marker);
            Assert.IsFalse(otherColor);
            Assert.IsTrue(original);
        }

        [Test]
        public void PartyMarkerCrossesTheArrowAndStackedMarkersShareSpace()
        {
            var root = new VisualElement();
            var map = new GameplayMinimap(root, "hud", "");
            var arrow = root.Q<Image>("hud-minimap-player");
            foreach (float x in new[] { -1f, 0f, 1f })
            {
                var point = Vector3.right * x;
                map.SetGroup(new[] { (1, "A", point), (2, "B", point) }, Vector3.zero, 1);
                map.FinishMarkers();
                float first = root.Q<Image>("minimap-group-0").style.translate.value.x.value;
                float second = root.Q<Image>("minimap-group-1").style.translate.value.x.value;
                Assert.AreEqual(92 + GameplayMinimap.Project(point, 1).x, first, .001f);
                Assert.That(Mathf.Abs(first - second), Is.GreaterThan(0).And.LessThan(16));
                Assert.That(arrow.style.opacity.value, Is.GreaterThan(0).And.LessThan(1));
            }
            map.SetGroup(System.Array.Empty<(int, string, Vector3)>(), Vector3.zero, 1);
            map.FinishMarkers();
            Assert.AreEqual(1, arrow.style.opacity.value);
        }

        [Test]
        public void CompassDoesNotSwapOverlappingIconsWhenDistancesCross()
        {
            var root = new VisualElement();
            using var ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "en", null, null);
            var compass = ui.Hud.Compass;
            compass.SetVisible(true);
            var first = FFWidgets.Texture("ui/en/world-map/markers/map_icon_17");
            var second = FFWidgets.Texture("ui/en/world-map/markers/map_icon_20");
            float? previous = null;
            foreach (float step in new[] { .001f, -.001f, 0, -.001f })
            {
                compass.Begin(step, "en");
                var point = new Vector3(step, 0, 10 + step);
                compass.Add(point, 17, first);
                compass.Add(Vector3.forward * 10, 20, second);
                compass.Finish(null, null, null, null);
                var icons = root.Query<Image>(className: "ff-compass-icon").ToList()
                    .Where(icon => icon.style.display.value == DisplayStyle.Flex).ToList();
                float x = icons.Single(icon => icon.image == first).style.translate.value.x.value;
                float y = icons.Single(icon => icon.image == second).style.translate.value.x.value;
                Assert.That(icons.Last().image, Is.SameAs(second));
                Assert.That(x, Is.EqualTo(GameplayCompass.Project(step, GameplayCompass.Bearing(point))).Within(.001f));
                Assert.That(y, Is.EqualTo(GameplayCompass.Project(step, 0)).Within(.001f));
                Assert.That(Mathf.Sign(x - y), Is.EqualTo(Mathf.Sign(step)));
                if (previous.HasValue) Assert.That(x, Is.EqualTo(previous.Value).Within(.1f));
                previous = x;
            }
        }

        [Test]
        public void CompassKeepsCustomSymbolsWithTheSameIconIdInOrderAcrossPublicationChanges()
        {
            var root = new VisualElement();
            using var ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "en", null, null);
            var compass = ui.Hud.Compass;
            compass.SetVisible(true);
            var first = FFWidgets.Texture(GameplayUiController.MinimapIconRoute(17));
            var second = FFWidgets.Texture(GameplayUiController.MinimapIconRoute(20));
            Assert.AreNotSame(first, second);

            Texture Draw(float offset, bool reverse)
            {
                var a = new Vector3(offset, 0, 20);
                var b = new Vector3(-offset, 0, 20);
                compass.Begin(0, "en");
                // Custom NPC symbols without a numeric map icon all use the fallback ID 18.
                compass.Add(reverse ? b : a, 18, reverse ? second : first);
                compass.Add(reverse ? a : b, 18, reverse ? first : second);
                compass.Finish(null, null, null, null);
                var markers = root.Query<Image>(className: "ff-compass-icon").ToList()
                    .Where(icon => icon.style.display.value == DisplayStyle.Flex).ToList();
                CollectionAssert.AreEquivalent(new[] { first, second }, markers.Select(marker => marker.image));
                foreach (var marker in markers)
                {
                    var point = marker.image == first ? a : b;
                    Assert.That(marker.style.translate.value.x.value,
                        Is.EqualTo(GameplayCompass.Project(0, GameplayCompass.Bearing(point))).Within(.001f));
                }
                return markers.Last().image;
            }

            var top = Draw(0, false);
            Assert.AreSame(top, Draw(0, true));
            Assert.AreSame(top, Draw(.05f, false));
            Assert.AreSame(top, Draw(-.05f, true));
        }

        [Test]
        public void CompassSharesABearingBeyondTheInitialPoolAndClearsOldMarkers()
        {
            var root = new VisualElement();
            using var ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "en", null, null);
            var compass = ui.Hud.Compass;
            var teammate = FFWidgets.Texture("ui/en/world-map/markers/map_icon_17");
            compass.SetVisible(true);
            compass.Begin(0, "en");
            for (int i = 0; i < 18; i++) compass.Add(Vector3.forward * (100 + i), 17, teammate);
            compass.Finish(null, null, null, null);
            var markers = root.Query<Image>(className: "ff-compass-icon").ToList()
                .Where(icon => icon.style.display.value == DisplayStyle.Flex).ToList();
            Assert.AreEqual(18, markers.Count);
            Assert.True(markers.All(icon => icon.style.translate.value.x.value == GameplayCompass.Project(0, 0)));

            compass.Begin(180, "en");
            compass.Finish(null, null, null, null);
            Assert.True(markers.All(icon => icon.style.display.value == DisplayStyle.None));
        }

        [Test]
        public void CompassDrawsPriorityZeroLastAndKeepsOneQuestPerLocation()
        {
            var root = new VisualElement();
            using var ui = new GameplayUiController(root, GameplayUiValidationData.Session(), "en", null, null);
            var compass = ui.Hud.Compass;
            var options = new SettingsPreferences();
            options.Set("display.compass", true);
            options.Set("compass_priorities.2", 7);
            options.Set("compass_priorities.15", 0);
            options.Apply();
            ui.ApplyDisplayPreferences(options.Committed);
            Texture2D Icon(int id) => FFWidgets.Texture(GameplayUiController.MinimapIconRoute(id));
            var point = Vector3.forward * 20;
            compass.Begin(0, "en");
            compass.Add(point, 15, Icon(15));
            compass.Add(point, 16, Icon(16));
            compass.Add(point * 2, 15, Icon(15));
            compass.Add(point * 2, 15, Icon(15));
            compass.Finish(point, Icon(2), null, null);
            var markers = root.Query<Image>(className: "ff-compass-icon").ToList()
                .Where(icon => icon.style.display.value == DisplayStyle.Flex).ToList();
            CollectionAssert.AreEqual(new[] { Icon(2), Icon(15) }, markers.Select(marker => marker.image));
            Assert.That(markers.Count(icon => icon.ClassListContains("ff-compass-active")), Is.EqualTo(1));
            Assert.That(markers[0].style.translate.value, Is.EqualTo(markers[1].style.translate.value));
        }

        [Test]
        public void CompassLimitsOffersButIncludesDistantTurnInsAndUntrackedEnemiesInTheCurrentArea()
        {
            var entry = GameplayUiValidationData.Entry();
            var load = entry.RawLoadData;
            // Two different missions end at Flapjack, who has several placements.
            Protocol0104.Write32(load, 2032, 5026);
            Protocol0104.Write32(load, 2032 + 52, 5060);
            Protocol0104.Write32(load, 2032 + 104, 450);
            Protocol0104.Write32(load, 2036 + 104, 55);
            Protocol0104.Write32(load, 2048 + 104, 1);
            Protocol0104.Write32(load, 2500, WorldMissionCatalog.Load().Find(5026).MissionId);
            var session = GameplayUiValidationData.Session();
            session.SetWorld(entry);
            Assert.True(GameplayCompass.InRange(150 * 150, true, offer: true));
            Assert.False(GameplayCompass.InRange(150 * 150 + 1, true, offer: true));
            var player = new Vector3(4200, 0, 4000);
            session.SetLocalPosition(player);
            var root = new VisualElement();
            using var ui = new GameplayUiController(root, session, "en", null, null);
            var compass = ui.Hud.Compass;
            compass.SetVisible(true);
            Assert.True(ui.ReceiveMapPresence(new ProtocolFrame(0x3100013b, ProtocolTravel.Words(3, 6,
                1, 3150, 350000, 500000, 0,
                2, 3150, 410000, 500000, 0,
                3, 55, 445000, 500000, 0,
                4, 2671, 427000, 410000, 0,
                5, 3150, 640000, 810000, 0, // a copy in the interior block
                6, 3150, 350000, 650000, 0)))); // the Darklands
            compass.Begin(0, "en");
            ui.PrepareCompassLocations(compass, RetrobutionMapLayout.Overworld);
            // A live NPC can move between map snapshots. The other placement of the same type remains.
            ui.AddLiveCompassContact(compass, player, 2, 3150, new Vector3(4120, 0, 5000), 16);
            ui.AddLiveCompassContact(compass, player, 4, 2671, new Vector3(4260, 0, 4100), 15);
            ui.AddCompassQuests(compass, player);
            compass.Finish(null, null, null, null);
            var icons = root.Query<Image>(className: "ff-compass-icon").ToList()
                .Where(icon => icon.style.display.value == DisplayStyle.Flex).ToList();
            Assert.That(icons.Count, Is.EqualTo(4));
            Assert.That(icons.Count(icon => icon.ClassListContains("ff-compass-secondary")), Is.EqualTo(1));
            Assert.That(icons.Count(icon => icon.image == FFWidgets.Texture(GameplayMinimap.Art + "map_icon_16")), Is.EqualTo(3));
            Assert.That(icons.Count(icon => icon.image == FFWidgets.Texture(GameplayMinimap.Art + "map_icon_15")), Is.EqualTo(1));
            foreach (int task in new[] { 450, 5026, 450 })
            {
                int mission = WorldMissionCatalog.Load().Find(task).MissionId;
                Assert.True(session.ApplyFrame(new ProtocolFrame(0x310000ef, ProtocolTravel.Words(mission))));
                compass.Begin(0, "en");
                ui.PrepareCompassLocations(compass, RetrobutionMapLayout.Overworld);
                ui.AddCompassQuests(compass, player);
                var goal = ui.FindObjectivePoint(player);
                Assert.That(goal.HasValue, Is.True);
                var target = FFWidgets.Texture(GameplayMinimap.Art + "map_icon_02");
                compass.Finish(goal - player, target, null, null);
                icons = root.Query<Image>(className: "ff-compass-icon").ToList()
                    .Where(icon => icon.style.display.value == DisplayStyle.Flex).ToList();
                Assert.AreEqual(4, icons.Count);
                Assert.AreEqual(1, icons.Count(icon => icon.image == target));
                Assert.That(icons.Single(icon => icon.ClassListContains("ff-compass-active")).image, Is.SameAs(target));
                Assert.AreEqual(2, icons.Count(icon => icon.image == FFWidgets.Texture(GameplayMinimap.Art + "map_icon_16")));
            }
            session.Relocate(75, 420000, 400000, 0);
            ui.ReceiveMapPresence(new ProtocolFrame(ProtocolTravel.WarpOk, System.Array.Empty<byte>()));
            Assert.That(ui.FindObjectivePoint(player), Is.Null, "An instance cannot borrow overworld placements.");
        }

        [Test]
        public void SelectingAnotherMissionReplacesEnemyMarkersAndClearsFinishedGoals()
        {
            var enemies = new HashSet<int>();
            var catalog = WorldMissionCatalog.Load();
            void Track(int task, int count)
            {
                var rule = catalog.Find(task);
                var quest = new GameplayQuestState(2, task, rule.KillTypes, new[] { count, 0, 0 }, rule.ItemIds, rule.ItemCounts);
                GameplayUiController.CollectObjectiveEnemies(enemies, rule, quest, System.Array.Empty<GameplayItemState>());
            }
            Track(450, 3); // no static waypoint
            Assert.That(enemies, Is.EquivalentTo(new[] { 55 }));
            Track(548, 4); // Eddy's task has a single destination, even with four kills left
            Assert.That(catalog.Find(548).WaypointNpc, Is.EqualTo(959));
            Assert.That(enemies, Is.Empty);
            Track(450, 0);
            Assert.That(enemies, Is.Empty);
            Track(450, 1);
            GameplayUiController.CollectObjectiveEnemies(enemies, null, null, System.Array.Empty<GameplayItemState>());
            Assert.That(enemies, Is.Empty);
        }

        [Test]
        public void DistantEnemyGoalsFollowServerPlacementsAndRemainingKillTypes()
        {
            // Task 5143 has three kill types, no terminator or explicit waypoint.
            var task = WorldMissionCatalog.Load().Find(5143);
            var entry = GameplayUiValidationData.Entry();
            var load = entry.RawLoadData;
            Protocol0104.Write32(load, 2032, task.TaskId);
            Protocol0104.Write32(load, 2500, task.MissionId);
            for (int i = 0; i < 3; i++)
            {
                Protocol0104.Write32(load, 2036 + i * 4, task.KillTypes[i]);
                Protocol0104.Write32(load, 2048 + i * 4, i < 2 ? 1 : 0);
            }
            var session = new GameplayUiSession(_ => new GameplayLevelLimits(1000, 10000));
            session.SetWorld(entry);
            var player = WorldCoordinates.FromServer(350000, 640000, 0);
            session.SetLocalPosition(player);
            using var ui = new GameplayUiController(new VisualElement(), session, "en", null, null);
            void CheckMapIcon(string address)
            {
                Assert.That(ui.Windows.Open(GameplayWindow.Map), Is.True);
                var marker = FFView.RequireClass<Image>(ui.Windows.View, "ff-world-map-marker");
                Assert.That(marker.userData, Is.EqualTo(-2));
                Assert.That(marker.image, Is.Not.Null.And.SameAs(FFWidgets.Texture(address)));
                ui.Windows.Close();
            }
            Vector3? Goal() => ui.FindObjectivePoint(player, RetrobutionMapLayout.Dark);
            Assert.That(Goal(), Is.Null);
            Assert.True(ui.ReceiveMapPresence(new ProtocolFrame(0x3100013b, ProtocolTravel.Words(3, 4,
                1, task.KillTypes[0], 359000, 640000, 0, // nearer but across the zone boundary
                2, task.KillTypes[0], 280000, 640000, 0,
                3, task.KillTypes[1], 220000, 640000, 0,
                4, task.KillTypes[2], 349000, 640000, 0)))); // already complete
            Assert.AreEqual(WorldCoordinates.FromServer(280000, 640000, 0), Goal());
            CheckMapIcon("ui/en/world-map/markers/map_icon_02");
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x31000034, ProtocolTravel.Words(task.KillTypes[0]))));
            Assert.AreEqual(WorldCoordinates.FromServer(220000, 640000, 0), Goal());
            Assert.True(ui.ReceiveMapPresence(new ProtocolFrame(0x3100013b,
                ProtocolTravel.Words(3, 2, 3, task.KillTypes[1], 230000, 640000, 0,
                    5, task.KillTypes[1], 200000, 640000, 0))));
            Assert.AreEqual(WorldCoordinates.FromServer(230000, 640000, 0), Goal());
            CheckMapIcon(GameplayMinimap.Art + "map_icon_02");
            Assert.True(session.ApplyFrame(new ProtocolFrame(0x31000034, ProtocolTravel.Words(task.KillTypes[1]))));
            Assert.That(Goal(), Is.Null);
        }

        [Test]
        public void EnemyMarkersMatchLoginCountsByTypeAndQuestDropsByInventory()
        {
            var enemies = new HashSet<int>();
            var rule = new WorldMissionDefinition { TaskId = 1, KillTypes = new[] { 55, 249, 0 }, KillCounts = new[] { 2, 3, 0 } };
            var quest = new GameplayQuestState(2, 1, new[] { 249, 55, 0 }, new[] { 1, 0, 0 }, new int[3], new int[3]);
            GameplayUiController.CollectObjectiveEnemies(enemies, rule, quest, System.Array.Empty<GameplayItemState>());
            Assert.That(enemies, Is.EquivalentTo(new[] { 249 }));

            rule = WorldMissionCatalog.Load().Find(1974);
            quest = new GameplayQuestState(2, 1974, new int[3], new int[3], rule.ItemIds, rule.ItemCounts);
            GameplayUiController.CollectObjectiveEnemies(enemies, rule, quest, System.Array.Empty<GameplayItemState>());
            Assert.That(enemies, Is.EquivalentTo(new[] { 2309 }));
            GameplayUiController.CollectObjectiveEnemies(enemies, rule, quest, new[] { new GameplayItemState(0, 8, 500, 1, 0) });
            Assert.That(enemies, Is.Empty);
        }

        [Test]
        public void SourceMapImagesResolveThroughImportedUxml()
        {
            var asset = AssetDatabase.LoadAssetAtPath<VisualTreeAsset>("Assets/UI/Views/Retrobution/WorldMap.uxml");
            Assert.That(asset, Is.Not.Null);
            var tree = asset.CloneTree();
            foreach (string name in new[] { "map-image", "map-player", "map-frame", "map-unavailable",
                "map-payzone-0", "map-payzone-1", "map-payzone-2", "map-payzone-3",
                "map-freezone-0", "map-freezone-1", "map-darkzone-0", "map-darkzone-1" })
            {
                var image = tree.Q<Image>(name);
                Assert.That(image, Is.Not.Null, name);
                Assert.That(RetrobutionImage.Bind(image), Is.Not.Null, name + " must resolve the source PNG through the imported USS asset URL.");
                Assert.That(image.style.backgroundImage.value.texture, Is.Null, "Background must be cleared before UV cropping.");
                Assert.That(image.image.width, Is.GreaterThan(1));
            }
            foreach (string name in new[] { "zoom-in", "zoom-out", "pan-up", "pan-down", "pan-left", "pan-right", "my-view", "world-view" })
                Assert.That(tree.Q<Button>(name), Is.Not.Null, name);
        }

        [Test]
        public void SourceZoneSelectionDoesNotTreatInstanceIdsAsRegionIndices()
        {
            Assert.That(RetrobutionMapLayout.Zone(0, new Vector3(6000, 0, 1000)), Is.EqualTo(RetrobutionMapLayout.Future));
            Assert.That(RetrobutionMapLayout.Zone(0, new Vector3(2000, 0, 6000)), Is.EqualTo(RetrobutionMapLayout.Dark));
            Assert.That(RetrobutionMapLayout.Zone(0, new Vector3(1000, 0, 1000)), Is.EqualTo(RetrobutionMapLayout.Overworld));
            Assert.That(RetrobutionMapLayout.Zone(0, new Vector3(5712, 0, 193)), Is.EqualTo(RetrobutionMapLayout.Future));
            Assert.That(RetrobutionMapLayout.Zone(0, new Vector3(4000, 0, 4000)), Is.EqualTo(RetrobutionMapLayout.Overworld));
            Assert.That(RetrobutionMapLayout.Zone(1, new Vector3(6000, 0, 1000)), Is.EqualTo(RetrobutionMapLayout.Unavailable));
        }

        [TestCase(RetrobutionMapLayout.Overworld, 0)]
        [TestCase(RetrobutionMapLayout.Future, 2)]
        [TestCase(RetrobutionMapLayout.Dark, 2)]
        [TestCase(RetrobutionMapLayout.Tutorial, 2)]
        public void EachRegionHasDistinctZoomLevelsInsideItsBounds(int zone, int first)
        {
            Rect bounds = RetrobutionMapLayout.Bounds(zone);
            Assert.That(RetrobutionMapLayout.MinStep(zone), Is.EqualTo(first));
            Assert.That(RetrobutionMapLayout.MaxStep, Is.GreaterThan(first));
            float previous = float.PositiveInfinity;
            for (int step = first; step <= RetrobutionMapLayout.MaxStep; step++)
            {
                Rect camera = RetrobutionMapLayout.Camera(zone, step, Vector2.one);
                Assert.That(camera.width, Is.LessThan(previous));
                Assert.That(camera.xMin, Is.GreaterThanOrEqualTo(bounds.xMin));
                Assert.That(camera.yMin, Is.GreaterThanOrEqualTo(bounds.yMin));
                Assert.That(camera.xMax, Is.LessThanOrEqualTo(bounds.xMax + .00001f));
                Assert.That(camera.yMax, Is.LessThanOrEqualTo(bounds.yMax + .00001f));
                previous = camera.width;
            }
        }

        [TestCase(15, 0)]
        [TestCase(16, 0)]
        [TestCase(31, 1)]
        [TestCase(14, 7)]
        [TestCase(34, 7)]
        [TestCase(23, 8)]
        [TestCase(25, 11)]
        [TestCase(27, 11)]
        [TestCase(18, 12)]
        public void MapIconsCanBeDisabledIndividuallyByCategory(int icon, int filter)
        {
            Assert.That(GameplayUiController.MapIconEnabled(icon, 1 << filter), Is.True);
            Assert.That(GameplayUiController.MapIconEnabled(icon, ~(1 << filter)), Is.False);
        }

        [Test]
        public void VendorWithoutCustomArtUsesTheVendorFilter()
        {
            var vendor = new WorldNpcDefinition { IsVendor = true };
            int icon = GameplayUiController.NpcIcon(vendor, NpcMissionStatus.None, false);
            Assert.That(icon, Is.EqualTo(10));
            Assert.That(GameplayUiController.MapIconEnabled(icon, 1 << 1), Is.True);
            Assert.That(GameplayUiController.NpcIcon(vendor, NpcMissionStatus.TurnIn, false), Is.EqualTo(16));
        }

        [Test]
        public void SourceUvClampsRegionsAndKeepsBottomOriginMarker()
        {
            Rect full = RetrobutionMapLayout.Camera(RetrobutionMapLayout.Overworld, 0, new Vector2(.2f, .9f));
            Assert.That(full, Is.EqualTo(new Rect(0, 0, 1, 1)));
            Rect zoom = RetrobutionMapLayout.Camera(RetrobutionMapLayout.Future, 2, Vector2.one);
            Rect bounds = RetrobutionMapLayout.Bounds(RetrobutionMapLayout.Future);
            Assert.That(zoom.xMax, Is.EqualTo(bounds.xMax).Within(.00001f));
            Rect west = RetrobutionMapLayout.Camera(RetrobutionMapLayout.Future, 2, Vector2.zero);
            Assert.That(west.xMin, Is.EqualTo(bounds.xMin).Within(.00001f));
            var ship = RetrobutionMapLayout.Marker(new Vector3(5658, 0, 336), west, new Rect(0, 0, 950, 624));
            Assert.True(RetrobutionMapLayout.ClickArea.Contains(ship), "Dexter's ship should clear the frame.");
            Assert.That(zoom.yMax, Is.EqualTo(bounds.yMax).Within(.00001f));
            Assert.That(zoom.width, Is.EqualTo(.25f));
            Assert.That(zoom.height, Is.EqualTo(.25f * .6568421f));
            var top = RetrobutionMapLayout.Marker(new Vector3(4096, 0, 8192), full, new Rect(0,0,950,624));
            Assert.That(top.x, Is.EqualTo(467)); Assert.That(top.y, Is.EqualTo(-8));
        }

        [Test]
        public void MapPointerUsesTheDrawnImageInsideTheOriginalClickArea()
        {
            var world = RetrobutionMapLayout.DrawRect(RetrobutionMapLayout.Overworld, 0, 2048, 2048);
            var full = new Rect(0, 0, 1, 1);
            Assert.That(RetrobutionMapLayout.TryMapPoint(new Vector2(75, 300), world, full, out _), Is.False,
                "The black side bar is outside the world image.");
            Assert.That(RetrobutionMapLayout.TryMapPoint(new Vector2(475, 30), world, full, out _), Is.False,
                "The upper chrome is outside the source ClickRect.");

            var target = RetrobutionMapLayout.Camera(RetrobutionMapLayout.Overworld, 1, new Vector2(.6f, .4f));
            var draw = RetrobutionMapLayout.DrawRect(RetrobutionMapLayout.Overworld, 1, 2048, 2048);
            var point = new Vector2(draw.width * .25f, draw.height * .75f);
            Assert.That(RetrobutionMapLayout.TryMapPoint(point, draw, target, out var uv), Is.True);
            Assert.That(uv.x, Is.EqualTo(target.x + target.width * .25f).Within(.0001f));
            Assert.That(uv.y, Is.EqualTo(target.y + target.height * .25f).Within(.0001f));
            var marker = RetrobutionMapLayout.Marker(new Vector3(uv.x * 8192, 0, uv.y * 8192), target, draw);
            Assert.That(Vector2.Distance(marker + Vector2.one * 8, point), Is.LessThan(.001f));
        }

        [TestCase(0, 2048, 2048)]
        [TestCase(0, 2048, 1024)]
        [TestCase(3, 2048, 2048)]
        public void GamepadCursorCanPlaceAWaypointAtEveryLimit(int step, int width, int height)
        {
            var draw = RetrobutionMapLayout.DrawRect(RetrobutionMapLayout.Overworld, step, width, height);
            var target = RetrobutionMapLayout.Camera(RetrobutionMapLayout.Overworld, step, Vector2.one * .5f);
            var center = RetrobutionMapLayout.ClickArea.center;
            Assert.That(RetrobutionMapLayout.ClampCursor(center, draw), Is.EqualTo(center));
            foreach (float x in new[] { -1000f, 1000f })
            foreach (float y in new[] { -1000f, 1000f })
            {
                var point = RetrobutionMapLayout.ClampCursor(new Vector2(x, y), draw);
                Assert.That(RetrobutionMapLayout.TryMapPoint(point, draw, target, out _), Is.True);
            }
        }

        [Test]
        public void SourceWorldAspectUsesOneThirdOffsetAndTwoThirdExtentReduction()
        {
            Rect rect = RetrobutionMapLayout.DrawRect(RetrobutionMapLayout.Overworld, 0, 2048, 2048);
            Assert.That(rect.x, Is.EqualTo((950f - 624) / 3).Within(.0001f));
            Assert.That(rect.width, Is.EqualTo(950f - (950f - 624) * 2 / 3).Within(.0001f));
            Assert.That(rect.height, Is.EqualTo(624));
            Assert.That(RetrobutionMapLayout.DrawRect(RetrobutionMapLayout.Overworld, 1, 2048,2048), Is.EqualTo(new Rect(0,0,950,624)));
        }

        [TestCase(4)]
        [TestCase(8)]
        [TestCase(16)]
        public void MinimapSubpixelPanMovesTheTextureByTheSameAmountAsTheMarker(int ratio)
        {
            var tiles = new List<TutorialMinimapLayout.Sample>();
            var image = new Image();
            var player = new Vector3(6316, 0, 1876);
            var movement = new Vector3(.125f, 0, .25f);
            TutorialMinimapLayout.Tiles(player, ratio, tiles);
            var before = tiles.Find(tile => tile.Tile == 16);
            GameplayMinimap.ApplyTileSample(image, before);
            Rect uv = image.uv;
            TutorialMinimapLayout.Tiles(player + movement, ratio, tiles);
            var after = tiles.Find(tile => tile.Tile == 16);
            GameplayMinimap.ApplyTileSample(image, after);
            Assert.That(image.uv, Is.Not.EqualTo(uv));
            // The projection must include changes to the destination when the crop crosses a seam.
            Vector2 Project(Vector2 point, Rect crop, Rect destination)
            {
                var local = Rect.PointToNormalized(crop, point);
                return Rect.NormalizedToPoint(destination, new Vector2(local.x, 1 - local.y));
            }
            Vector2 pixel = uv.center;
            var shift = Project(pixel, image.uv, after.Destination) - Project(pixel, uv, before.Destination);
            var expected = GameplayMinimap.Project(-movement, ratio);
            Assert.That(shift.x, Is.EqualTo(expected.x).Within(.001f));
            Assert.That(shift.y, Is.EqualTo(expected.y).Within(.001f));
            Assert.That(image.style.scale.value.value.x * 148, Is.EqualTo(after.Destination.width).Within(.001f));
            Assert.That(image.style.translate.value.y.value, Is.EqualTo(after.Destination.y).Within(.001f));
        }

        [Test]
        public void MapCameraZoomAndPanUseTheSameTimeAtDifferentRefreshRates()
        {
            var start = new Rect(0, 0, 1, 1);
            var target = RetrobutionMapLayout.Camera(RetrobutionMapLayout.Future, 3, new Vector2(.77f, .24f));
            var frame = RetrobutionMapLayout.Advance(start, target, 1f / 60);
            Assert.That(frame.x, Is.EqualTo(.2f * target.x).Within(.00001f));
            var half = RetrobutionMapLayout.Advance(start, target, 1f / 120);
            var twice = RetrobutionMapLayout.Advance(half, target, 1f / 120);
            Assert.That(Vector2.Distance(twice.position, frame.position), Is.LessThan(.00001f));
            Assert.That(Vector2.Distance(twice.size, frame.size), Is.LessThan(.00001f));
        }
    }
}

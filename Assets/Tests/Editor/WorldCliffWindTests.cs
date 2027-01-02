using FFOne.Editor;
using FFOne.UI;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WorldCliffWindTests
    {
        [Test]
        public void StrongWindKeepsItsGainAcrossClipEndsAndResumesAfterReload()
        {
            var wind = new WorldWind();
            try
            {
                var weights = new decimal[WindDistribution.Levels];
                weights[5] = 100;
                wind.SetDistribution(new WindDistribution(weights));
                for (int time = 0; time <= 720; time++)
                    Assert.AreEqual(.1f, wind.Advance(time, 1, 3), .001f);
                var heading = wind.Heading;
                var flow = wind.Flow;
                wind.Suspend();
                Assert.False(WorldWind.Enabled);
                Assert.AreEqual(Vector3.zero, WorldWind.Velocity);
                Assert.Zero(wind.Advance(720, 0, 3));
                Assert.AreEqual(flow, wind.Flow);
                Assert.AreEqual(heading, wind.Heading);
                Assert.AreEqual(.1f, wind.Advance(721, 1, 3), .001f);
                Assert.AreEqual(.85f, wind.Advance(722, 2, 3, 10), .001f);
                heading = wind.Heading;
                wind.Suspend();
                Assert.AreEqual(Vector3.zero, wind.PlayerDrift);
                Assert.AreEqual(.85f, wind.Advance(723, 2, 3, 10), .001f);
                Assert.AreEqual(heading, wind.Heading);
                Assert.AreEqual(.1f, wind.Advance(724, 2, 3), .001f);
                Assert.Zero(wind.Advance(725, 1, 3, 4));
            }
            finally { wind.Stop(); }
        }

        [Test]
        public void ReloadingTheSameInfectedZonePreservesTheCurrentForecast()
        {
            var root = new GameObject("Weather reload");
            try
            {
                var stream = root.AddComponent<WorldStreamer>();
                var camera = root.AddComponent<Camera>();
                camera.enabled = false;
                stream.View = camera;
                stream.MapNumber = 7;
                stream.WindEnabled = true;
                var wind = root.AddComponent<WorldCliffWind>();
                LifecycleTest.Invoke(wind, "Awake");
                LifecycleTest.Invoke(wind, "LateUpdate");
                var direction = WorldWind.FoliageVelocity.normalized;
                LifecycleTest.Invoke(wind, "OnDisable");
                Assert.False(WorldWind.Enabled);
                LifecycleTest.Invoke(wind, "LateUpdate");
                Assert.Less(Vector3.Distance(direction, WorldWind.FoliageVelocity.normalized), .0001f);
                stream.View = null;
                LifecycleTest.Invoke(wind, "LateUpdate");
                Assert.False(WorldWind.Enabled);
                stream.View = camera;
                LifecycleTest.Invoke(wind, "LateUpdate");
                Assert.Less(Vector3.Distance(direction, WorldWind.FoliageVelocity.normalized), .0001f);
                stream.MapNumber = 105;
                LifecycleTest.Invoke(wind, "LateUpdate");
                Assert.AreEqual(Vector3.zero, WorldWind.FoliageVelocity);
                stream.View = null;
                LifecycleTest.Invoke(wind, "LateUpdate");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void InfectedZonesHaveIndependentWindTablesEvenWhenNamesOrCoordinatesMatch()
        {
            var maps = WindDistribution.Locations().Where(place => place.Map > 0).ToArray();
            var travel = WorldTravelCatalog.Load();
            CollectionAssert.AreEquivalent(travel.EpisodeMaps.Concat(new[] { 5, 18 }), maps.Select(place => place.Map));
            Assert.AreEqual(maps.Length, maps.Select(place => WindDistribution.FilePath("dir", place)).Distinct().Count());
            var position = new Vector3(3300, 0, 3300);
            var area = WindDistribution.Resolve(0, position);
            var house = WindDistribution.Resolve(7, position);
            var otherHouse = WindDistribution.Resolve(17, position);
            Assert.AreEqual(house.District, otherHouse.District);
            Assert.AreNotEqual(house.Key, otherHouse.Key);
            Assert.AreNotEqual(WindDistribution.FilePath("dir", area), WindDistribution.FilePath("dir", house));
            Assert.IsNull(WindDistribution.Resolve(105, position));
        }

        [Test]
        public void EnclosedMapsAndRoomsRequireExplicitWindPermission()
        {
            var settings = new WorldCellLighting.Settings();
            var point = Vector3.zero;
            Assert.False(settings.AllowsWind(105, point, false));
            settings.windyInstances = new[] { 105 };
            Assert.True(settings.AllowsWind(105, point, false));
            Assert.False(settings.AllowsWind(106, point, false));
            settings.rooms = new[] { new WorldCellLighting.Room { bounds = new Bounds(point, Vector3.one), exposure = 1 } };
            Assert.False(settings.AllowsWind(105, point, false));
            Assert.False(settings.AllowsWind(0, point, true));
            settings.rooms[0].allowWind = true;
            Assert.True(settings.AllowsWind(0, point, true));
        }

        [Test]
        public void FosterDoorLeadsUnderTheTerrainWhileStayingOnTheSameMap()
        {
            using var cell = new GroundingTestCell();
            var terrain = cell.AddTerrain("map_09_08");
            var surface = new SurfaceInfection(terrain.GetComponent<Terrain>(), terrain.GetComponent<TerrainCollider>());
            var warps = WorldTravelCatalog.Load().Warps;
            foreach (int id in new[] { 295, 296 })
            {
                var warp = warps.Single(row => row.Id == id);
                var point = WorldCoordinates.FromServer(warp.X, warp.Y, warp.Z);
                Assert.Zero(warp.Map);
                Assert.True(surface.Contains(point));
                Assert.AreEqual(id == 295, surface.HasTerrainOverhead(point));
            }
        }

        [Test]
        public void EnteringShelterStopsEvenForcedWindAndExitingRestartsIt()
        {
            var root = new GameObject("Indoor weather");
            try
            {
                var stream = root.AddComponent<WorldStreamer>();
                stream.View = root.AddComponent<Camera>();
                stream.View.enabled = false;
                stream.WindEnabled = true;
                var wind = root.AddComponent<WorldCliffWind>();
                LifecycleTest.Invoke(wind, "Awake");
                wind.OverrideWind(10);
                void Check(int map, Vector3 position, bool sheltered)
                {
                    stream.MapNumber = map;
                    stream.Anchor = position;
                    LifecycleTest.Invoke(wind, "LateUpdate");
                    Assert.AreEqual(sheltered ? 0 : 10, WorldWind.Speed, .001f);
                    Assert.AreEqual(sheltered ? 0 : 10, WorldWind.FoliageVelocity.magnitude, .001f);
                    Assert.AreEqual(sheltered ? 0 : 1, wind.PlayerDrift.magnitude, .001f);
                }
                var outside = new Vector3(3300, 0, 3300);
                Check(0, outside, false);
                Check(105, outside, true);
                Check(7, outside, false);
                Check(0, new Vector3(6500, 0, 6500), true);
                Check(0, outside, false);
                LifecycleTest.Invoke(wind, "OnDisable");
                Assert.Zero(WorldWind.Speed);
                Check(0, outside, false);
                stream.View = null;
                LifecycleTest.Invoke(wind, "LateUpdate");
                Assert.False(WorldWind.Enabled);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void DistrictWindHonoursTheCurrentOverrideAndChangesOnRelease()
        {
            var weights = new decimal[11];
            weights[9] = .1m;
            weights[10] = 99.9m;
            var storm = new WindDistribution(weights);
            Assert.AreEqual(9, storm.StrengthFor(0));
            Assert.AreEqual(10, storm.StrengthFor(1));
            Assert.AreEqual(10, storm.StrengthFor(999));
            weights[9] = 0;
            Assert.Throws<System.IO.InvalidDataException>(() => new WindDistribution(weights));
            weights[10] = 100;
            var wind = new WorldWind();
            try
            {
                wind.SetDistribution(new WindDistribution(weights));
                wind.Advance(10, 1, 0);
                Assert.AreEqual(10, wind.Strength);
                Assert.True(wind.ShowRibbons);
                Assert.AreEqual(100, SpeedEffects.SpeedClass(wind.PlayerDrift), .001f);
                wind.Advance(11, 1, 0, 3);
                Assert.False(wind.ShowRibbons);
                Assert.AreEqual(Vector3.zero, wind.PlayerDrift);
                weights[10] = 0;
                weights[0] = 100;
                wind.SetDistribution(new WindDistribution(weights));
                wind.Advance(30, 1, 0, 3);
                Assert.AreEqual(3, wind.Strength);
                wind.Advance(71, .5f, 0);
                Assert.Zero(wind.Strength);
                Assert.AreEqual(2, WorldWind.Speed, .001f);
                wind.Advance(72, 1.5f, 0);
                Assert.Zero(WorldWind.Speed);
            }
            finally { wind.Stop(); }
        }

        [Test]
        public void WindBelowFourKeepsASteadyBreezeWithoutGusts()
        {
            var wind = new WorldWind();
            try
            {
                for (int strength = 0; strength < 4; strength++)
                {
                    var weights = new decimal[WindDistribution.Levels];
                    weights[strength] = 100;
                    wind.SetDistribution(new WindDistribution(weights));
                    for (int i = 0; i < 30; i++)
                    {
                        wind.Advance(strength * 60 + i * 2, 2, 0);
                        Assert.False(wind.CanGust);
                        Assert.False(wind.ShowRibbons);
                        if (i > 0) Assert.AreEqual(strength, wind.Flow.magnitude, .001f);
                    }
                }
                wind.Advance(240, 1, 0, 4);
                Assert.True(wind.CanGust);
            }
            finally { wind.Stop(); }
        }

        [Test]
        public void OnlyStrongWindMovesThePlayerDownwindInSpeedClasses()
        {
            var wind = new WorldWind();
            try
            {
                wind.Advance(0, 1, 0);
                int[] speeds = { 0, 0, 0, 0, 0, 0, 1, 5, 10, 50, 100 };
                for (int strength = 0; strength < speeds.Length; strength++)
                {
                    wind.Advance(strength + 1, .016f, 0, strength);
                    var drift = wind.PlayerDrift;
                    Assert.AreEqual(speeds[strength], SpeedEffects.SpeedClass(drift), .001f);
                    Assert.Zero(drift.y);
                    if (strength >= 6) Assert.AreEqual(1, Vector3.Dot(drift.normalized, wind.Flow.normalized), .001f);
                }
            }
            finally { wind.Stop(); }
            Assert.AreEqual(Vector3.zero, wind.PlayerDrift);
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(144)]
        public void OneCentimetrePerSecondSurvivesLargeWorldCoordinates(int fps)
        {
            var root = new GameObject("Wind drift");
            try
            {
                var start = new Vector3(6250, 1000, 6200);
                root.transform.position = start;
                var floor = root.AddComponent<BoxCollider>();
                floor.center = Vector3.down;
                floor.size = new Vector3(8, 2, 8);
                var motor = new GameObject("player").AddComponent<CharacterController>();
                motor.transform.SetParent(root.transform, false);
                NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                float vertical = 0, age = 0, delta = 1f / fps;
                var velocity = new Vector3(.006f, 0, .008f);
                var remainder = Vector3.zero;
                for (int i = 0; i < fps * 2; i++)
                {
                    var sweep = NativePlayerMotor.DriftSweep(motor.transform.position, velocity, delta, ref remainder);
                    NativePlayerMotor.Step(motor, sweep, ref vertical, ref age, delta, false, false);
                }
                var distance = motor.transform.position - start;
                Assert.AreEqual(.012f, distance.x, .001f);
                Assert.AreEqual(.016f, distance.z, .001f);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void WindDistrictsShareTilesButKeepTheFutureSeparate()
        {
            var area = CharacterLocations.Resolve(410000, 260000);
            var adjacent = CharacterLocations.Resolve(410000, 310000);
            var future = CharacterLocations.Resolve(670000, 60000);
            Assert.AreEqual(area.District, future.District);
            Assert.AreEqual(WindDistribution.FilePath("dir", area), WindDistribution.FilePath("dir", adjacent));
            Assert.AreNotEqual(WindDistribution.FilePath("dir", area), WindDistribution.FilePath("dir", future));
            Assert.True(WindDistribution.TryPercent("0,1", out var percent));
            Assert.AreEqual(.1m, percent);
            foreach (string value in new[] { "0.01", "-1", "100.1", "", "1e2", "NaN" })
                Assert.False(WindDistribution.TryPercent(value, out _), value);
        }

        [Test]
        public void WeatherRibbonsStayTwoThousandCoordinatesAwayInEveryWindDirection()
        {
            var anchor = WorldCoordinates.FromServer(624183, 142003, -4393);
            for (int angle = 0; angle < 360; angle += 15)
            for (int lane = 0; lane < WorldCliffWind.WeatherLanes; lane++)
            {
                var gust = WorldCliffWind.Gust.Weather(anchor, angle, lane);
                Assert.AreEqual(.3f, gust.PeakOpacity);
                Assert.AreEqual(1, gust.ProximityFade(anchor));
                Assert.Zero(gust.ProximityFade(gust.Point(.5f)));
                for (int step = 0; step <= 32; step++)
                {
                    var delta = gust.Point(step / 32f) - anchor;
                    delta.y = 0;
                    Assert.GreaterOrEqual(delta.magnitude - .42f - .12f, 20);
                }
            }
        }

        [Test]
        public void CalmWeatherKeepsOnlyFoliageMovingAtStrengthOne()
        {
            var wind = new WorldWind();
            try
            {
                wind.Advance(10, .016f, 0, 5);
                Assert.AreEqual(WorldWind.Velocity, WorldWind.FoliageVelocity);
                wind.Advance(11, .016f, 0, 1);
                var breeze = WorldWind.Velocity;
                wind.Advance(12, .016f, 0, 0);
                Assert.AreEqual(Vector3.zero, WorldWind.Velocity);
                Assert.AreEqual(breeze, WorldWind.FoliageVelocity);
            }
            finally { wind.Stop(); }
            Assert.AreEqual(Vector3.zero, WorldWind.Velocity);
            Assert.AreEqual(1, WorldWind.FoliageVelocity.magnitude);
        }

        [Test]
        public void GustsKeepTheirSpreadAndAlwaysAdvanceDownwind()
        {
            var wind = Quaternion.Euler(0, 47.5f, 0) * Vector3.forward;
            for (int i = 0; i <= 20; i++)
            {
                var gust = new WorldCliffWind.Gust(Vector3.zero, i / 20f);
                Assert.AreEqual(.72f, gust.PeakOpacity);
                var start = gust.Point(0);
                var course = gust.Point(1) - start;
                float angle = Vector3.SignedAngle(wind, course, Vector3.up);
                Assert.That(angle, Is.EqualTo(-22.5f + 45 * i / 20f).Within(.01f));
                for (int step = 1; step <= 32; step++)
                {
                    var end = gust.Point(step / 32f);
                    Assert.Greater(Vector3.Dot(end - start, wind), 0);
                    start = end;
                }
            }
        }

        [Test]
        public void ClientWindUsesTheWorldParticleShaderAndQuietFilteredAmbience()
        {
            var scene = EditorSceneManager.OpenPreviewScene(FrontendProject.ScenePath);
            try
            {
                var effect = scene.GetComponentInChildren<WorldStreamer>(true).GetComponent<WorldCliffWind>();
                Assert.True(effect && effect.enabled);
                Assert.AreEqual("FFOne/WorldParticle", effect.ribbon.shader.name);
                Assert.Greater(effect.ribbon.renderQueue, 3002, "Draw after the water surface");
                Assert.AreEqual("ambience_cliff_wind", effect.wind.name);
                Assert.AreEqual(AudioClipLoadType.Streaming, effect.wind.loadType);
                using var settings = new SerializedObject(effect);
                Assert.That(settings.FindProperty("volume").floatValue, Is.InRange(.01f, .25f));
                Assert.That(settings.FindProperty("cutoff").floatValue, Is.InRange(500, 3000));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [Test]
        public void OnlyExposedDeepDropsInTheFutureEmitWind()
        {
            var root = new GameObject("Cliff");
            var data = new TerrainData { heightmapResolution = 33, size = new Vector3(150, 1, 150) };
            var anchor = new Vector3(6221, -57, 1474);
            var stream = root.AddComponent<WorldStreamer>();
            var wind = root.AddComponent<WorldCliffWind>();
            Mesh mesh = null;
            try
            {
                stream.View = root.AddComponent<Camera>();
                stream.View.enabled = false;
                stream.Anchor = anchor;
                wind.ribbon = AssetDatabase.LoadAssetAtPath<Material>("Assets/Rendering/Effects/CliffWind.mat");
                LifecycleTest.Invoke(wind, "Awake");
                var renderer = root.GetComponentInChildren<MeshRenderer>();
                var source = root.GetComponentInChildren<AudioSource>();
                Assert.AreEqual("Ambience", source.outputAudioMixerGroup.name);
                Assert.True(source.loop && !source.playOnAwake && source.GetComponent<AudioLowPassFilter>());
                using var cell = new GroundingTestCell();
                cell.AddTerrain(data, anchor - new Vector3(75, 55, 75));
                var water = GameObject.CreatePrimitive(PrimitiveType.Plane);
                cell.AddRoot(water);
                water.layer = SurfaceInfection.WaterLayer;
                water.transform.position = anchor - Vector3.up * 43;
                water.transform.localScale = Vector3.one * 15;
                var bridge = new GameObject("Bridge").AddComponent<BoxCollider>();
                cell.AddRoot(bridge.gameObject);
                bridge.size = new Vector3(150, 1, 150);
                bridge.transform.position = anchor - Vector3.up * 3;
                cell.Present(stream);

                bool VisibleAt(Vector3 position)
                {
                    stream.Anchor = position;
                    Physics.SyncTransforms();
                    LifecycleTest.Invoke(wind, "LateUpdate");
                    return renderer.enabled;
                }

                Assert.False(VisibleAt(anchor), "Solid bridge covers the water");
                bridge.enabled = false;
                Assert.True(VisibleAt(anchor + Vector3.right * 5));
                mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                Assert.That(mesh.vertexCount, Is.GreaterThan(0));
                Assert.Less(mesh.bounds.max.y, anchor.y);
                Assert.Greater(mesh.bounds.min.y, water.transform.position.y);
                foreach (var vertex in mesh.vertices)
                {
                    var delta = vertex - stream.Anchor;
                    delta.y = 0;
                    Assert.GreaterOrEqual(delta.magnitude, 20);
                }
                water.layer = SurfaceInfection.FusionMatterLayer;
                Assert.True(VisibleAt(anchor));
                stream.ApplyGraphics(new JObject { ["particles"] = 1 });
                Assert.False(VisibleAt(anchor));
                stream.ApplyGraphics(new JObject { ["particles"] = 2 });
                Assert.True(VisibleAt(anchor));
                Assert.False(VisibleAt(anchor + Vector3.right * 150), "Leaving the edge");
                Assert.True(VisibleAt(anchor));
                LifecycleTest.Invoke(wind, "OnDisable");
                Assert.False(renderer.enabled);
                Assert.True(VisibleAt(anchor));
                Assert.That(root.GetComponentsInChildren<AudioSource>(), Has.Length.EqualTo(1));
                stream.Tutorial = true;
                Assert.False(VisibleAt(anchor));
                stream.Tutorial = false;
                stream.MapNumber = 1;
                Assert.False(VisibleAt(anchor));
                stream.MapNumber = 0;
                Assert.False(VisibleAt(water.transform.position + Vector3.up * 5), "Shallow bank");
                water.transform.position = new Vector3(anchor.x, -70, anchor.z);
                Assert.False(VisibleAt(anchor + Vector3.up * 20), "Inland pool seen from a roof");
                water.SetActive(false);
                Assert.False(VisibleAt(anchor), "Bare ground");
            }
            finally
            {
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(data);
            }
            Assert.False(mesh);
        }
    }
}

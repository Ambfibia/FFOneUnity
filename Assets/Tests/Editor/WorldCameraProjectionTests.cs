using System.Reflection;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using FFOne.Content;
using FFOne.Creation;
using FFOne.Editor;
using FFOne.World;
using FFOne.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class WorldCameraProjectionTests
    {
        bool previousFog;
        FogMode previousFogMode;
        float previousDensity;
        Color previousFogColor;
        Vector4 previousShaderFog, previousShaderLight;
        GameObject cameraOwner, targetOwner;
        WorldCameraProjection projection;
        WorldStreamer stream;
        Camera camera;
        Camera[] otherMainCameras;

        void UseTestCamera()
        {
            // Edit Mode can leave the open scene's tagged camera ahead of this fixture.
            otherMainCameras = Camera.allCameras.Where(c => c != camera && c.CompareTag("MainCamera")).ToArray();
            foreach (var other in otherMainCameras) other.enabled = false;
            camera.tag = "MainCamera";
            Assert.AreSame(camera, Camera.main);
        }

        [TestCase(0f, true)]
        [TestCase(9.49f, true)]
        [TestCase(9.5f, false)]
        [TestCase(20.99f, false)]
        [TestCase(21f, true)]
        public void StreetLampScheduleUsesWorldTime(float hour, bool lit)
        {
            Assert.AreEqual(lit, WorldDaylight.LampsOn(hour));
        }

        [Test]
        public void DaylightMovesThroughSouthAndFadesOverSixHours()
        {
            WorldDaylight At(float hour) => new(hour, 7);
            Assert.False(At(6.49f).Day);
            Assert.That(At(6.51f).Sun.x, Is.GreaterThan(.99f));
            Assert.That(At(13).Sun.z, Is.LessThan(-.49f));
            Assert.That(At(19.49f).Sun.x, Is.LessThan(-.99f));
            Assert.False(At(19.5f).Day);
            Assert.That(At(6).Dimming, Is.EqualTo(.9f));
            Assert.That(At(9).Dimming, Is.EqualTo(.45f).Within(.0001f));
            Assert.Zero(At(12).Dimming);
            Assert.Zero(At(18).Dimming);
            Assert.That(At(21).Dimming, Is.EqualTo(At(9).Dimming));
            Assert.That(At(0).Dimming, Is.EqualTo(.9f));
            Assert.AreEqual(At(14).Sun, At(14).Shadow);
            Assert.AreEqual(Vector3.zero, new WorldDaylight(14, 0).Shadow);
        }

        [TestCase(1, 12f)]
        [TestCase(2, 6f)]
        [TestCase(3, 3f)]
        [TestCase(4, 1f)]
        [TestCase(5, .5f)]
        [TestCase(6, 1f / 6)]
        public void PeriodicSunShadowsHoldAndInterpolate(int refresh, float hours)
        {
            Vector3 Direction(float hour) => new WorldDaylight(hour, refresh).Shadow;
            float start = 13 - hours * .5f;
            Vector3 before = Direction(start - .002f);
            Vector3 midway = Direction(start + 1f / 120);
            Vector3 after = Direction(start + .02f);
            Assert.Greater(before.x, midway.x);
            Assert.Greater(midway.x, after.x);
            Assert.AreEqual(after, Direction(13));
        }

        [Test]
        public void TemporaryWindRestoresWeatherEvenAfterReplacingTheOverride()
        {
            var wind = new WorldWind();
            try
            {
                wind.Advance(100, 1, 0);
                int baseline = wind.Strength;
                wind.Advance(101, .016f, 0, 10);
                Assert.AreEqual(10, wind.Flow.magnitude, .001f);
                wind.Advance(135, .016f, 0, 0);
                Assert.AreEqual(Vector3.zero, wind.Flow);
                wind.Advance(195, .016f, 0);
                Assert.AreEqual(baseline, wind.Strength);
                Assert.AreEqual(baseline, wind.Flow.magnitude, .001f);
            }
            finally { wind.Stop(); }
        }

        [Test]
        public void WindTicketsPreserveTheConfiguredDistribution()
        {
            var counts = new int[11];
            for (int ticket = 0; ticket < 1000; ticket++) counts[WorldWind.StrengthFor(ticket)]++;
            CollectionAssert.AreEqual(new[] { 150, 254, 300, 230, 30, 20, 10, 5, 1, 0, 0 }, counts);
        }

        [TestCase("StreetFurniture/Lights/StreetLight_Downtown/Prefabs/StreetLight_Downtown_Part04")]
        [TestCase("StreetFurniture/Lights/StreetLight_SBKN/Prefabs/StreetLight_SBKN_Part01")]
        [TestCase("Props/Decoration/CampFire_BWCK/Prefabs/CampFire_BWCK_01_Part01")]
        [TestCase("Props/Decoration/CampFire_DLDT/Prefabs/CampFire_DLDT_01_Part02")]
        public void LocalLightIsInheritedByTheAuthoredModel(string path)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Environment/" + path + ".prefab");
            Assert.IsNotNull(prefab, path);
            var lamp = prefab.GetComponentInChildren<Light>();
            Assert.IsNotNull(lamp, path);
            Assert.AreEqual(LightType.Point, lamp.type);
            Assert.IsNotNull(lamp.GetComponent<WorldLightRange>());
            Assert.That(lamp.color.r, Is.GreaterThan(lamp.color.b));
            // Prefab assets have no active scene hierarchy or live renderer bounds.
            // The authored light is parented directly to its visible mesh.
            var model = lamp.transform.parent;
            Assert.IsNotNull(model, path);
            Assert.IsNotNull(model.GetComponent<MeshRenderer>(), path);
            var filter = model.GetComponent<MeshFilter>();
            Assert.IsNotNull(filter, path);
            Assert.IsNotNull(filter.sharedMesh, path);
            Assert.IsTrue(filter.sharedMesh.bounds.Contains(lamp.transform.localPosition), path);
        }

        [TestCase("03")]
        [TestCase("22")]
        public void TimeMachineCeilingLampsKeepTheirReachAtReducedIntensity(string part)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Environment/Props/Industrial/TimeMachine/Prefabs/TimeMachine_01_Part{part}.prefab");
            var lamp = prefab.GetComponentInChildren<Light>();
            Assert.AreEqual(3360, lamp.intensity);
            Assert.AreEqual(48, lamp.range);
        }

        [TestCase(19)]
        [TestCase(44)]
        public void TimeMachineUsesTheLampWithoutThePaintedCone(int part)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Environment/Props/Industrial/TimeMachine/Prefabs/TimeMachine_01_Part{part}.prefab");
            Assert.False(prefab.GetComponentInChildren<MeshRenderer>().enabled);
        }

        [TestCase("StreetLight_SBKN/Prefabs/StreetLight_SBKN_Part01")]
        [TestCase("Lamp_BWCK/Prefabs/Lamp_BWCK_01_Part01")]
        [TestCase("Lighting_OBWH/Prefabs/Lighting_OBWH_Part02")]
        public void StreetLampPostsRestoreDaytimeShadowsAndFollowTheClockAfterReactivation(string path)
        {
            UseTestCamera();
            var clock = new Network.WorldClock(0);
            projection.Entry = new Network.WorldEntry { Clock = clock };
            Apply(District(1, 1, 0, Color.white, Color.white, Color.white));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Environment/StreetFurniture/Lights/" + path + ".prefab");
            var post = Object.Instantiate(prefab, targetOwner.transform).GetComponentInChildren<WorldLampPost>();
            var mesh = post.GetComponent<MeshRenderer>();
            var authored = mesh.shadowCastingMode;
            Assert.AreNotEqual(ShadowCastingMode.Off, authored);
            void At(int hour)
            {
                clock.Synchronize(Network.ProtocolTravel.Words(hour * 60 * 5000, 0));
                LifecycleTest.Invoke(projection, "LateUpdate");
            }

            LifecycleTest.Invoke(post, "Awake");
            LifecycleTest.Invoke(post, "OnEnable");
            At(12);
            Assert.AreEqual(authored, mesh.shadowCastingMode);
            At(22);
            Assert.AreEqual(ShadowCastingMode.Off, mesh.shadowCastingMode);
            LifecycleTest.Invoke(post, "OnDisable");
            Assert.AreEqual(authored, mesh.shadowCastingMode);
            LifecycleTest.Invoke(post, "OnEnable");
            Assert.AreEqual(ShadowCastingMode.Off, mesh.shadowCastingMode);
            At(10);
            Assert.AreEqual(authored, mesh.shadowCastingMode);
            LifecycleTest.Invoke(post, "OnDisable");
        }

        [TestCase("Item", 40f)]
        [TestCase("buff", 11f)]
        [TestCase("challenge", 211f)]
        [TestCase("secret", 131f)]
        public void CocoEggLightMatchesTheShellAndFollowsStreetLampsWithoutTakingShadows(string variant, float hue)
        {
            UseTestCamera();
            stream.Anchor = camera.transform.position;
            Apply(District(1, 1, 0, Color.white, Color.white, Color.white));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Characters/Collectibles/Prefabs/shineni_{variant}.prefab");
            var egg = Object.Instantiate(prefab, targetOwner.transform);
            egg.transform.position = stream.Anchor;
            var shell = egg.GetComponentInChildren<SkinnedMeshRenderer>();
            var range = egg.GetComponentInChildren<WorldLightRange>();
            var lamp = range.GetComponent<Light>();
            LifecycleTest.Invoke(range, "Awake");
            LifecycleTest.Invoke(range, "OnEnable");
            Assert.AreEqual(LightType.Point, lamp.type);
            var bounds = shell.sharedMesh.bounds;
            float height = Mathf.Abs(shell.transform.TransformVector(bounds.size).y);
            Assert.That(lamp.range, Is.EqualTo(height * 1.5f).Within(.001f));
            Assert.Less(Vector3.Distance(lamp.transform.position, shell.transform.TransformPoint(bounds.center)), .001f);
            // The four prefabs use the mean shell hue weighted by visible mesh area.
            Color.RGBToHSV(lamp.color, out float actual, out float saturation, out _);
            Assert.That(actual * 360, Is.EqualTo(hue).Within(3));
            Assert.Greater(saturation, .5f);

            void At(int hour, int minute)
            {
                projection.Entry.Clock.Synchronize(Network.ProtocolTravel.Words((hour * 60 + minute) * 5000, 0));
                LifecycleTest.Invoke(projection, "LateUpdate");
                LifecycleTest.Invoke(range, "LateUpdate");
            }
            At(20, 59);
            Assert.False(lamp.enabled);
            Assert.Zero(projection.CameraLighting().OverheadDimming);
            At(21, 0);
            Assert.True(lamp.enabled);
            Assert.AreEqual(.3f, projection.CameraLighting().OverheadDimming);
            Assert.That(lamp.intensity, Is.GreaterThan(0f).And.LessThan(.01f));
            Assert.AreEqual(LightShadows.None, lamp.shadows);
            Assert.Zero(projection.CameraLighting().Darkness.z);
            LifecycleTest.Invoke(range, "OnDisable");
            Assert.False(lamp.enabled);
            LifecycleTest.Invoke(range, "OnEnable");
            At(9, 29);
            Assert.True(lamp.enabled);
            camera.transform.position += Vector3.forward * 40;
            LifecycleTest.Invoke(range, "LateUpdate");
            Assert.False(lamp.enabled);
            camera.transform.position = stream.Anchor;
            At(9, 30);
            Assert.False(lamp.enabled);
            Assert.Zero(projection.CameraLighting().OverheadDimming);
        }

        [Test]
        public void StreetLampFadesToADistantGlowWithoutSpendingAShadow()
        {
            UseTestCamera();
            stream.Anchor = camera.transform.position;
            Apply(District(1, 1, 0, Color.black, Color.black, Color.white));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/World/Settings/StreetLamp.prefab");
            var lamp = Object.Instantiate(prefab, targetOwner.transform).GetComponent<Light>();
            var range = lamp.GetComponent<WorldLightRange>();
            LifecycleTest.Invoke(range, "Awake");
            LifecycleTest.Invoke(range, "OnEnable");

            void At(float distance, int hour, bool lit, int glows)
            {
                lamp.transform.position = camera.transform.position + Vector3.forward * distance;
                projection.Entry.Clock.Synchronize(Network.ProtocolTravel.Words(hour * 60 * 5000, 0));
                LifecycleTest.Invoke(projection, "LateUpdate");
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.AreEqual(lit, lamp.enabled);
                Assert.AreEqual(glows, projection.LightGlows.Count);
                if (!lit) Assert.AreEqual(LightShadows.None, lamp.shadows);
            }

            At(10, 23, true, 0);
            At(48, 23, true, 1);
            At(55, 23, false, 1);
            At(90, 23, false, 1);
            At(camera.farClipPlane + 1, 23, false, 0);
            At(90, 12, false, 0);
            At(10, 23, true, 0);
        }

        [TestCase("Characters/NPCs/npc_passenger_car/Prefabs/npc_passenger_car", 2)]
        [TestCase("Characters/NPCs/npc_pickup_truck/Prefabs/npc_pickup_truck", 2)]
        [TestCase("Characters/Player/Vehicles/vehicle_hovercara/Prefabs/vehicle_hovercara", 2)]
        [TestCase("Characters/Player/Vehicles/vehicle_jetbike/Prefabs/vehicle_jetbike", 2)]
        [TestCase("Environment/Vehicles/Buses/DowntownBus/Prefabs/DowntownBus", 1)]
        public void VehicleLightsFollowTheClockRangeAndVisibility(string path, int lenses)
        {
            UseTestCamera();
            stream.Anchor = camera.transform.position;
            Apply(District(1, 1, 0, Color.black, Color.black, Color.white));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + path + ".prefab");
            var model = Object.Instantiate(prefab, targetOwner.transform);
            var lamp = model.GetComponentsInChildren<Light>(true).Single();
            if (lenses == 2)
            {
                Assert.AreEqual(LightType.Spot, lamp.type);
                Assert.Greater(lamp.transform.forward.z, .9f);
                Assert.Less(lamp.transform.forward.y, 0);
                Assert.Greater(model.transform.InverseTransformPoint(lamp.transform.position).z, 0);
            }
            else
            {
                Assert.AreEqual(LightType.Point, lamp.type);
                Assert.Greater(lamp.color.b, lamp.color.g);
                Assert.Greater(lamp.color.g, lamp.color.r);
                var core = model.transform.InverseTransformPoint(lamp.transform.position);
                Assert.That(core.y, Is.InRange(4.4f, 9.5f));
                Assert.Less(new Vector2(core.x, core.z).magnitude, .1f);
            }

            var range = lamp.GetComponent<WorldLightRange>();
            LifecycleTest.Invoke(range, "Awake");
            LifecycleTest.Invoke(range, "OnEnable");
            void At(float distance, int hour, bool lit, int expected)
            {
                model.transform.position = camera.transform.position - Vector3.forward * distance;
                projection.Entry.Clock.Synchronize(Network.ProtocolTravel.Words(hour * 60 * 5000, 0));
                LifecycleTest.Invoke(projection, "LateUpdate");
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.AreEqual(lit, lamp.enabled);
                Assert.AreEqual(expected, projection.LightGlows.Count);
                Assert.AreEqual(LightShadows.None, lamp.shadows);
                Assert.Zero(projection.CameraLighting().Darkness.z);
            }

            At(12, 12, false, 0);
            At(12, 23, true, lenses);
            LifecycleTest.Invoke(range, "OnDisable");
            Assert.False(lamp.enabled);
            LifecycleTest.Invoke(range, "OnEnable");
            At(12, 23, true, lenses);
            At(90, 23, false, lenses);
            At(-12, 23, true, lamp.type == LightType.Point ? 1 : 0);
            foreach (var renderer in model.GetComponentsInChildren<Renderer>()) renderer.enabled = false;
            At(12, 23, false, 0);
        }

        [TestCase("VFX/Vehicles/board/board", false)]
        [TestCase("VFX/Vehicles/cloud/cloud", false)]
        [TestCase("VFX/Vehicles/standard_tail1/standard_tail1", false)]
        [TestCase("Characters/NPCs/npc_monkey_skyway_agent_black/Prefabs/npc_monkey_skyway_agent_black", false)]
        [TestCase("Characters/Player/Traversal/item_broom_01/Prefabs/item_broom_01", false)]
        [TestCase("Characters/NPCs/npc_nano_station/Prefabs/npc_nano_station", true)]
        public void AttachedLightFollowsTheModelAndStopsWhenDisabled(string path, bool station)
        {
            UseTestCamera();
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/" + path + ".prefab");
            var model = Object.Instantiate(prefab, camera.transform.position, Quaternion.identity, targetOwner.transform);
            var range = model.GetComponentsInChildren<WorldLightRange>(true).Single();
            var lamp = range.GetComponent<Light>();
            LifecycleTest.Invoke(range, "Awake");
            LifecycleTest.Invoke(range, "OnEnable");
            LifecycleTest.Invoke(range, "LateUpdate");
            Assert.IsTrue(lamp.enabled);
            Assert.AreEqual(LightShadows.None, lamp.shadows);
            if (station)
            {
                var street = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/World/Settings/StreetLamp.prefab");
                Assert.AreEqual(street.GetComponent<Light>().intensity * .5f, lamp.intensity);
                Assert.Greater(lamp.color.b, lamp.color.g);
                Assert.Greater(lamp.color.g, lamp.color.r);
            }
            else
            {
                Assert.That(lamp.intensity, Is.InRange(.1f, 1));
                Assert.Greater(lamp.color.r, lamp.color.g);
                Assert.Greater(lamp.color.g, lamp.color.b);
            }
            LifecycleTest.Invoke(range, "OnDisable");
            Assert.IsFalse(lamp.enabled);
            LifecycleTest.Invoke(range, "OnEnable");
            LifecycleTest.Invoke(range, "LateUpdate");
            Assert.IsTrue(lamp.enabled);
            if (path.StartsWith("Characters/"))
            {
                foreach (var renderer in model.GetComponentsInChildren<Renderer>(true)) renderer.enabled = false;
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.IsFalse(lamp.enabled);
            }
        }

        [TestCase("03")]
        [TestCase("04")]
        public void DexterHouseSignalsPulseAtTheColouredLenses(string part)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Environment/Buildings/Residential/DexterHouse_SBDX/Prefabs/DexterHouse_SBDX_01_Part{part}.prefab");
            var model = Object.Instantiate(prefab, targetOwner.transform);
            var ranges = model.GetComponentsInChildren<WorldLightRange>();
            Assert.AreEqual(7, ranges.Length);
            var shell = model.GetComponentInChildren<MeshRenderer>();
            var vertices = shell.GetComponent<MeshFilter>().sharedMesh.vertices;
            int amberCount = 0;
            foreach (var range in ranges)
            {
                var lamp = range.GetComponent<Light>();
                var center = shell.transform.InverseTransformPoint(lamp.transform.position);
                Assert.Less(vertices.Min(v => Vector3.Distance(v, center)), .6f, center.ToString());
                bool amber = lamp.color.g > .5f;
                if (amber) amberCount++;
                Assert.AreEqual(amber ? .1f : 1, range.Pulse(0), .001f);
                Assert.AreEqual(amber ? 1 : .1f, range.Pulse(.8f), .001f);
                LifecycleTest.Invoke(range, "Awake");
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.IsTrue(lamp.enabled);
                Assert.AreEqual(LightShadows.None, lamp.shadows);
                shell.enabled = false;
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.IsFalse(lamp.enabled);
                shell.enabled = true;
            }
            Assert.AreEqual(3, amberCount);
        }

        [TestCase("RoadSignal_Downtown", "01")]
        [TestCase("BuildingLight_Downtown", "02")]
        public void AnimatedSignalFollowsItsEmissionTrack(string asset, string part)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Environment/StreetFurniture/Lights/{asset}/Prefabs/{asset}_01_Part{part}.prefab");
            var model = Object.Instantiate(prefab, targetOwner.transform);
            var range = model.GetComponentInChildren<WorldLightRange>();
            var lamp = range.GetComponent<Light>();
            var shell = range.Glow;
            var material = new Material(shell.sharedMaterial);
            try
            {
                shell.sharedMaterial = material;
                LifecycleTest.Invoke(range, "Awake");
                material.SetVector("_Emission", Vector4.zero);
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.IsFalse(lamp.enabled);
                material.SetVector("_Emission", Vector4.one);
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.IsTrue(lamp.enabled);
                Assert.AreEqual(LightShadows.None, lamp.shadows);
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void NightDimsOrdinaryWaterButPreservesFusionMatter()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            UseTestCamera();
            var surface = GameObject.CreatePrimitive(PrimitiveType.Plane);
            var material = new Material(Shader.Find("FFOne/NativeWater"));
            try
            {
                surface.layer = 31;
                surface.transform.position = stream.Anchor = new Vector3(768, 900, 768);
                surface.GetComponent<Renderer>().sharedMaterial = material;
                camera.transform.position = surface.transform.position + Vector3.up * 3;
                camera.transform.forward = Vector3.down;
                camera.backgroundColor = Color.black;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.cullingMask = 1 << surface.layer;
                camera.allowHDR = camera.allowMSAA = false;
                Color32 At(int hour, bool infected)
                {
                    material.SetFloat("_InfectionPulse", infected ? 1 : 0);
                    projection.Entry.Clock.Synchronize(Network.ProtocolTravel.Words(hour * 60 * 5000, 0));
                    Apply(District(1, 1, 0, Color.black, Color.black, Color.white));
                    return CaptureLighting(null, 64, 64)[32 * 64 + 32];
                }
                var day = At(12, false);
                var night = At(0, false);
                Assert.Greater(day.b, 100);
                Assert.Less(night.b, day.b * .6f);
                var fusion = At(12, true);
                Assert.Greater(fusion.g, 20);
                Assert.AreEqual(fusion.g, At(0, true).g, 2);
                Assert.False(ShaderUtil.ShaderHasError(material.shader));
                Assert.False(ShaderUtil.ShaderHasError(Shader.Find("FFOne/WaterFlow")));
            }
            finally
            {
                Object.DestroyImmediate(surface);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void DistantGlowRendersOnlyInFrontOfTheSceneDepth()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            var wall = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var material = new Material(Shader.Find("FFOne/Pavement"));
            try
            {
                wall.layer = 31;
                wall.transform.position = camera.transform.position + Vector3.forward * 40;
                wall.transform.localScale = Vector3.one * 30;
                material.SetColor("_BaseColor", Color.black);
                wall.GetComponent<Renderer>().sharedMaterial = material;
                camera.cullingMask = 1 << wall.layer;
                camera.allowHDR = camera.allowMSAA = false;
                Apply(District(1, 1, 0, Color.black, Color.black, Color.white));
                byte Draw(float distance)
                {
                    projection.LightGlows.Clear();
                    projection.LightGlows.Add(camera.transform.position + Vector3.forward * distance, .4f, Color.red);
                    return CaptureLighting(null, 64, 64)[32 * 64 + 32].r;
                }
                Assert.Less(Draw(80), 26);
                Assert.Greater(Draw(20), 128);
                Assert.False(ShaderUtil.ShaderHasError(Resources.Load<Shader>("WorldLightGlows")));
            }
            finally
            {
                Object.DestroyImmediate(wall);
                Object.DestroyImmediate(material);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NightVehiclesIlluminateTheRoad(bool slider)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            UseTestCamera();
            var origin = new Vector3(768, 900, 768);
            stream.Anchor = origin;
            camera.transform.position = origin + (slider ? new Vector3(13, 9, 20) : new Vector3(5, 3.8f, 12));
            camera.transform.LookAt(origin + (slider ? new Vector3(0, 4, 0) : new Vector3(0, .6f, 1.6f)));
            camera.fieldOfView = 36;
            projection.Entry.Clock.Synchronize(Network.ProtocolTravel.Words(23 * 60 * 5000, 0));
            Apply(District(1, 1, 1, new Color(.3f, .4f, .6f), new Color(.35f, .45f, .65f), Color.white));
            var road = GameObject.CreatePrimitive(PrimitiveType.Plane);
            var pavement = new Material(Shader.Find("FFOne/Pavement"));
            try
            {
                pavement.SetColor("_BaseColor", new Color(.55f, .58f, .61f));
                road.GetComponent<Renderer>().sharedMaterial = pavement;
                road.transform.position = origin;
                road.transform.localScale = Vector3.one * 10;

                if (slider)
                    Object.Instantiate(NativeModelAssets.Load(Network.ProtocolSlider.Model), origin,
                        Quaternion.identity, targetOwner.transform);
                else
                {
                    void Traffic(int type, Vector3 offset)
                    {
                        var prefab = NativeModelAssets.Load(WorldNpcCatalog.Load().Find(type).Model);
                        var model = Object.Instantiate(prefab, origin + offset, Quaternion.identity, targetOwner.transform);
                        WorldNpcSkins.Apply(model, type);
                        LifecycleTest.Invoke(model.GetComponentInChildren<NativeNpcAnimator>(), "LateUpdate");
                    }
                    Traffic(2917, new Vector3(-2.2f, 0, .3f));
                    Traffic(2922, new Vector3(2.2f, 0, -2.6f));
                }

                var lamps = targetOwner.GetComponentsInChildren<WorldLightRange>();
                Assert.AreEqual(slider ? 1 : 2, lamps.Length);
                var before = CaptureLighting(null, 1280, 720);
                foreach (var range in lamps)
                {
                    LifecycleTest.Invoke(range, "Awake");
                    LifecycleTest.Invoke(range, "OnEnable");
                    LifecycleTest.Invoke(range, "LateUpdate");
                }
                var lit = CaptureLighting(slider ? "slider-core" : "traffic-headlights", 1280, 720);
                int brighter = 0;
                for (int i = 0; i < lit.Length; i++)
                    if (lit[i].b > before[i].b + 15) brighter++;
                Assert.Greater(brighter, 500);
            }
            finally
            {
                Object.DestroyImmediate(road);
                Object.DestroyImmediate(pavement);
            }
        }

        [Test]
        public void DestroyingTheCaveCameraDoesNotTurnItsLightIntoAnOutdoorLight()
        {
            var range = targetOwner.AddComponent<WorldLightRange>();
            var lamp = range.GetComponent<Light>();
            var cave = new GameObject("Temporary cave camera");
            cave.transform.SetParent(targetOwner.transform, false);
            range.CaveCamera = cave.AddComponent<WorldCameraProjection>();
            LifecycleTest.Invoke(range, "Awake");
            LifecycleTest.Invoke(range, "OnEnable");
            Object.DestroyImmediate(cave);
            LifecycleTest.Invoke(range, "LateUpdate");
            Assert.IsFalse(lamp.enabled);

            range.CaveCamera = null;
            LifecycleTest.Invoke(range, "LateUpdate");
            Assert.IsTrue(lamp.enabled);
        }

        [TestCase("BWCK")]
        [TestCase("DLDT")]
        public void CampfiresFlickerWithoutCastingShadowsFromTheLogs(string district)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Environment/Props/Decoration/CampFire_{district}/Prefabs/CampFire_{district}_01_Assembly_01.prefab");
            var model = Object.Instantiate(prefab, targetOwner.transform);
            var range = model.GetComponentInChildren<WorldLightRange>();
            LifecycleTest.Invoke(range, "Awake");
            var samples = Enumerable.Range(0, 100).Select(i => range.Flicker(i * .05f)).ToArray();
            Assert.That(samples.Max() - samples.Min(), Is.GreaterThan(.1f));
            Assert.That(samples.Min(), Is.GreaterThan(.5f));
            Assert.That(samples.Max(), Is.LessThan(1.5f));
            var logs = model.GetComponentsInChildren<MeshRenderer>();
            Assert.IsNotEmpty(logs);
            foreach (var renderer in logs) Assert.AreEqual(ShadowCastingMode.Off, renderer.shadowCastingMode);
        }

        [SetUp]
        public void SetUp()
        {
            previousFog = RenderSettings.fog;
            previousFogMode = RenderSettings.fogMode;
            previousDensity = RenderSettings.fogDensity;
            previousFogColor = RenderSettings.fogColor;
            previousShaderFog = Shader.GetGlobalVector("_FFWorldFog");
            previousShaderLight = Shader.GetGlobalVector("_FFWorldAmbienceLight");
            cameraOwner = new GameObject("World ambience camera");
            camera = cameraOwner.AddComponent<Camera>();
            camera.farClipPlane = 1800;
            camera.transform.position = new Vector3(768, 0, 768);
            projection = cameraOwner.AddComponent<WorldCameraProjection>();
            // Keep authored daytime comparisons independent of the test machine's local time.
            var clock = new Network.WorldClock(0);
            clock.Synchronize(Network.ProtocolTravel.Words(12 * 60 * 5000, 0));
            projection.Entry = new Network.WorldEntry { Clock = clock };
            LifecycleTest.Invoke(projection, "Awake");
            LifecycleTest.Invoke(projection, "OnEnable");
            targetOwner = new GameObject("Distant streaming anchor");
            stream = targetOwner.AddComponent<WorldStreamer>();
            stream.View = camera;
            stream.Anchor = new Vector3(1792, 0, 1792);
        }

        [TearDown]
        public void TearDown()
        {
            if (otherMainCameras != null)
            {
                foreach (var other in otherMainCameras)
                    if (other) other.enabled = true;
                otherMainCameras = null;
            }
            LifecycleTest.Invoke(projection, "OnDisable");
            Object.DestroyImmediate(cameraOwner);
            Object.DestroyImmediate(targetOwner);
            RenderSettings.fog = previousFog;
            RenderSettings.fogMode = previousFogMode;
            RenderSettings.fogDensity = previousDensity;
            RenderSettings.fogColor = previousFogColor;
            Shader.SetGlobalVector("_FFWorldFog", previousShaderFog);
            Shader.SetGlobalVector("_FFWorldAmbienceLight", previousShaderLight);
        }

        static WorldCellLighting.Settings SceneLighting(int x, int z)
        {
            string id = WorldTileReference.IdAt(x, z);
            var scene = EnvironmentWorldWorkspace.OpenPreview(id);
            try
            {
                var settings = WorldCellLighting.Read(scene);
                Assert.NotNull(settings, id);
                return settings;
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        static (Vector2Int grid, WorldCameraProjection.LightingSample sample) District(
            int x, int z, float depth, Color fog, Color sky, Color light, Material material = null,
            WorldCellLighting.Settings settings = null) =>
            (new Vector2Int(x, z), new WorldCameraProjection.LightingSample
            {
                Density = depth * .005f, Fog = fog, Sky = sky, Light = light, Material = material, Settings = settings
            });

        void Apply(params (Vector2Int grid, WorldCameraProjection.LightingSample sample)[] districts)
        {
            projection.Configure(stream, stream.Tutorial);
            foreach (var (grid, sample) in districts) projection.CacheLighting(grid, sample);
            LifecycleTest.Invoke(projection, "LateUpdate");
        }

        void ApplyGraphics(Newtonsoft.Json.Linq.JObject graphics)
        {
            stream.ApplyGraphics(graphics);
            projection.ApplyGraphics(graphics);
        }

        [Test]
        public void SunFollowsTheMapClockBeforeAnyRateCommand()
        {
            stream.Anchor = camera.transform.position;
            stream.sun = targetOwner.AddComponent<Light>();
            stream.sun.type = LightType.Directional;
            camera.transform.forward = new WorldDaylight(13, 7).Sun;
            var sky = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Sky/Materials/PastSkybox.mat");
            var district = District(1, 1, 1, new Color(.25f, .55f, 1), Color.blue, Color.white, sky);
            var skybox = camera.GetComponent<Skybox>();
            foreach (int hour in new[] { 11, 13, 15, 23 })
            {
                var clock = Network.Protocol0104.DecodeWorldTime(Network.ProtocolTravel.Words(hour * 60 * 5000));
                projection.Entry = new Network.WorldEntry { Clock = clock };
                Apply(district);
                var expected = new WorldDaylight(clock.Hour, 7);
                var sun = (Vector3)skybox.material.GetVector("_CycleSun");
                // The live clock keeps advancing during camera setup. X decreases from east to west.
                Assert.That(sun.x, Is.InRange(expected.Sun.x - .0001f, new WorldDaylight(hour, 7).Sun.x + .0001f));
                Assert.AreEqual(WorldDaylight.LampsOn(clock.Hour), projection.StreetLampsOn);
                if (expected.Day)
                    Assert.That(Vector3.Distance(-sun, stream.sun.transform.forward), Is.LessThan(.001f));
                else
                    Assert.AreEqual(LightShadows.None, stream.sun.shadows);
                if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Null)
                    CaptureLighting($"world-clock-{hour}");
            }
        }

        [Test]
        public void WorldCycleAndGraphicsShadowIntervalLeaveTutorialLightingUntouched()
        {
            var graphics = (Newtonsoft.Json.Linq.JObject)SettingsPreferences.Defaults()["graphics"];
            stream.sun = targetOwner.AddComponent<Light>();
            stream.sun.type = LightType.Directional;
            var authored = stream.sun.transform.rotation;
            var sky = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Sky/Materials/PastSkybox.mat");
            var district = District(1, 1, 0, Color.white, Color.white, Color.white, sky);
            stream.Anchor = camera.transform.position;
            var skybox = camera.GetComponent<Skybox>();
            void At(int hour)
            {
                projection.Entry.Clock.Synchronize(Network.ProtocolTravel.Words(hour * 60 * 5000, 0));
                Apply(district);
            }

            ApplyGraphics(graphics);
            At(0);
            Assert.AreEqual(.9f, projection.CameraLighting().Darkness.w);
            Assert.AreEqual(1f, skybox.material.GetFloat("_Night"));
            Assert.True(projection.StreetLampsOn);
            Assert.AreEqual(LightShadows.None, stream.sun.shadows);
            stream.Tutorial = true;
            At(0);
            Assert.Zero(projection.Darkness);
            Assert.Zero(projection.NanoLightStrength);
            Assert.False(projection.StreetLampsOn);
            Assert.AreEqual(Color.white, camera.backgroundColor);
            Assert.AreEqual(LightShadows.Soft, stream.sun.shadows);
            At(12);
            Assert.AreEqual(authored, stream.sun.transform.rotation);

            stream.Tutorial = false;
            At(12);
            Assert.AreNotEqual(authored, stream.sun.transform.rotation);
            graphics["shadow_refresh"] = 0;
            ApplyGraphics(graphics);
            At(12);
            Assert.AreEqual(authored, stream.sun.transform.rotation);
            Assert.AreEqual(new WorldDaylight(12, 0).Sun, (Vector3)skybox.material.GetVector("_CycleSun"));
            Assert.Zero(skybox.material.GetFloat("_Night"));
            At(0);
            Assert.AreEqual(.9f, projection.Darkness);
            Assert.True(projection.StreetLampsOn);
        }

        [Test]
        public void DaytimeNanoLightFollowsThePlayersDistrictEvenWithADetachedCamera()
        {
            var clock = new Network.WorldClock(0);
            void At(int hour, int minute)
            {
                clock.Synchronize(Network.ProtocolTravel.Words((hour * 60 + minute) * 5000, 0));
                LifecycleTest.Invoke(projection, "LateUpdate");
            }
            projection.Entry = new Network.WorldEntry { Clock = clock };
            stream.DetachedView = camera.transform;
            Apply(District(1, 1, 0, Color.white, Color.white, Color.white),
                District(3, 3, 0, Color.white, Color.white, Color.white,
                    settings: new WorldCellLighting.Settings { night = 1 }));
            At(9, 30);
            Assert.False(projection.StreetLampsOn);
            Assert.AreEqual(1, projection.NanoLightStrength);
            stream.Anchor = camera.transform.position;
            At(20, 59);
            Assert.Zero(projection.NanoLightStrength);
            At(21, 0);
            Assert.True(projection.StreetLampsOn);
            Assert.Positive(projection.NanoLightStrength);
            At(9, 30);
            Assert.Zero(projection.NanoLightStrength);
        }

        [Test]
        public void GrassContactFollowsFeetWithoutWritingGlobalState()
        {
            var previous = Shader.GetGlobalVector("_FFGrassContact");
            Apply(District(3, 3, 0, Color.white, Color.white, Color.white));
            stream.Anchor += new Vector3(3, 1, 2);
            Assert.AreEqual(new Vector4(1795, 1, 1794, 1), projection.CameraLighting().Contact);
            Assert.AreEqual(previous, Shader.GetGlobalVector("_FFGrassContact"));
        }

        [Test]
        public void CaveLightFollowsThePlayerAndLeavesPortraitsAndOtherRoomsAlone()
        {
            var previous = Shader.GetGlobalVector("_FFWorldDarkness");
            stream.MapNumber = 130;
            stream.Anchor = WorldCoordinates.FromServer(749808, 653852, -7500);
            camera.transform.position = stream.Anchor;
            Apply(District(14, 12, 0, Color.white, Color.white, Color.white, settings: SceneLighting(14, 12)),
                District(15, 13, 0, Color.white, Color.white, Color.white, settings: SceneLighting(15, 13)),
                District(1, 1, 0, Color.white, Color.white, Color.white, settings: SceneLighting(1, 1)));
            Assert.AreEqual(1, projection.Darkness);
            Assert.AreEqual(CameraClearFlags.SolidColor, camera.clearFlags);
            Assert.AreEqual(1, projection.CameraLighting().Darkness.x);
            Assert.AreEqual(previous, Shader.GetGlobalVector("_FFWorldDarkness"));
            stream.Anchor -= Vector3.forward * 256;
            LifecycleTest.Invoke(projection, "LateUpdate");
            Assert.AreEqual(0, projection.Darkness);
            Assert.Zero(projection.CameraLighting().Fog.w);
            Assert.True(projection.IsCave(new Vector3(15 * 512 + 442, -72, 13 * 512 + 409)));
            Assert.False(projection.IsCave(new Vector3(15 * 512 + 17, -64, 13 * 512 + 470)));
            Assert.False(projection.IsCave(new Vector3(2853, -50, 2209)));
            Assert.True(projection.IsCave(new Vector3(596.12f, -133, 985.67f)));
            Assert.False(projection.IsCave(new Vector3(564.31f, -91, 724.16f)));
            Assert.False(projection.IsCave(new Vector3(907.65f, 10.43f, 715.58f)));
        }

        [Test]
        public void AuthoredRoomsRespectSharedFacesAndTheRotatedTutorialCell()
        {
            var lab = SceneLighting(12, 14);
            Assert.AreEqual(1.86f, lab.Exposure(new Vector3(248, -52, 280)));
            Assert.AreEqual(1.86f, lab.Exposure(new Vector3(271, -34, 247)));
            Assert.AreEqual(0, lab.Exposure(new Vector3(200, -40, 256)));
            Assert.AreEqual(1, lab.Exposure(new Vector3(200, -40, 256.1f)));
            var cave = SceneLighting(12, 13);
            Assert.AreEqual(0, cave.Exposure(new Vector3(144, -40, 336)));
            Assert.AreEqual(1, cave.Exposure(new Vector3(144.1f, -40, 336)));
            Assert.AreEqual(1, cave.Exposure(new Vector3(144, -40, 335.9f)));
            stream.Tutorial = true;
            stream.Anchor = Tutorial.TutorialController.ToWorld(596, -133, 985);
            Apply(District(Tutorial.TutorialScenery.SquareX, Tutorial.TutorialScenery.SquareZ,
                0, Color.white, Color.white, Color.white, settings: SceneLighting(1, 1)));
            Assert.True(projection.InCave);
            Assert.False(projection.IsCave(Tutorial.TutorialController.ToWorld(596, -115, 985)));
            Assert.False(projection.IsCave(Tutorial.TutorialController.ToWorld(596, -133, 900)));
        }

        [Test]
        public void NearestPointShadowFollowsThePlayerAcrossCompetingLights()
        {
            Apply(District(1, 1, 0, Color.white, Color.white, Color.white));
            var mushroom = new GameObject("Mushroom").AddComponent<Light>();
            var nano = new GameObject("Nano").AddComponent<Light>();
            mushroom.transform.SetParent(targetOwner.transform);
            nano.transform.SetParent(targetOwner.transform);
            mushroom.transform.position = stream.Anchor + Vector3.right;
            nano.transform.position = camera.transform.position = stream.Anchor + Vector3.left * 3;
            stream.DetachedView = camera.transform;
            projection.OfferPointShadow(nano);
            projection.OfferPointShadow(mushroom);
            Assert.AreEqual(LightShadows.Soft, mushroom.shadows);
            Assert.AreEqual(LightShadows.None, nano.shadows);
            Assert.True(nano.enabled);
            projection.OfferPointShadow(nano);
            Assert.AreEqual(LightShadows.Soft, mushroom.shadows);
            projection.ReleasePointShadow(mushroom);
            mushroom.range = .5f;
            projection.OfferPointShadow(mushroom);
            ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["shadow"] = 1 });
            projection.OfferPointShadow(nano);
            Assert.AreEqual(LightShadows.None, mushroom.shadows);
            Assert.AreEqual(LightShadows.Hard, nano.shadows);
            ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["shadow"] = 0 });
            projection.OfferPointShadow(nano);
            projection.OfferPointShadow(mushroom);
            Assert.AreEqual(LightShadows.None, nano.shadows);
            Assert.AreEqual(LightShadows.None, mushroom.shadows);
            Assert.AreEqual(new Vector4(0, 0, 1, 0), projection.CameraLighting().Darkness);
        }

        [TestCase("01")]
        [TestCase("02")]
        [TestCase("03")]
        [TestCase("04")]
        public void SporePulseTurnsOffTheLightAndRestartsWithoutHidingTheModel(string variant)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Environment/Props/Industrial/SEngine_DLFL/Prefabs/SEngine_DLFL_{variant}_Part01.prefab");
            var model = Object.Instantiate(prefab, targetOwner.transform);
            var range = model.GetComponentInChildren<WorldLightRange>();
            var lamp = range.GetComponent<Light>();
            var shell = range.GetComponentInParent<Renderer>();
            var body = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Environment/Props/Industrial/SEngine_DLFL/Prefabs/SEngine_DLFL_{variant}_Part02.prefab")
                .GetComponentInChildren<Renderer>();
            // The additive shell must never hide the cap underneath at the trough of the pulse.
            Assert.IsTrue(body.enabled);
            Assert.Zero(shell.sharedMaterial.GetFloat("_ZWrite"));
            Assert.Greater(shell.sharedMaterial.renderQueue, body.sharedMaterial.renderQueue);
            Assert.AreEqual(Vector4.zero, body.sharedMaterial.GetVector("_CaveEmission"));
            Assert.Greater(body.localBounds.size.magnitude, shell.localBounds.size.magnitude * .9f);
            var material = new Material(shell.sharedMaterial);
            try
            {
                shell.sharedMaterial = material;
                LifecycleTest.Invoke(range, "Awake");
                float authored = lamp.intensity;
                material.SetVector("_Emission", Vector4.one * .5f);
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.That(lamp.intensity, Is.EqualTo(authored).Within(.0001f));
                material.SetVector("_Emission", Vector4.one * .000001f);
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.IsFalse(lamp.enabled);
                Assert.Zero(lamp.intensity);
                Assert.IsTrue(shell.enabled);
                material.SetVector("_Emission", Vector4.one);
                LifecycleTest.Invoke(range, "LateUpdate");
                Assert.IsTrue(lamp.enabled);
                Assert.Greater(lamp.intensity, authored);
            }
            finally { Object.DestroyImmediate(material); }
        }

        [TestCase("01_Part01")]
        [TestCase("01_Part03")]
        [TestCase("02_Part02")]
        [TestCase("02_Part04")]
        [TestCase("02_1_Part02")]
        [TestCase("02_1_Part03")]
        public void MushroomLightsKeepTheirAuthoredWorldRangeAcrossModelScales(string variant)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                $"Assets/Environment/Vegetation/Shrubs/Plant_BWLL/Prefabs/Plant_BWLL_{variant}.prefab");
            var model = Object.Instantiate(prefab, targetOwner.transform);
            model.transform.localScale = Vector3.one * 2;
            var range = model.GetComponentInChildren<WorldLightRange>();
            var lamp = range.GetComponent<Light>();
            float radius = lamp.range;
            float brightness = lamp.intensity;
            LifecycleTest.Invoke(range, "Awake");
            LifecycleTest.Invoke(range, "LateUpdate");
            Assert.AreEqual(radius, lamp.range);
            Assert.AreEqual(brightness, lamp.intensity);
            LifecycleTest.Invoke(range, "OnDisable");
            Assert.IsFalse(lamp.enabled);
        }

        [Test]
        public void TimeLabCeilingLightReachesTheRoom()
        {
            string path = EnvironmentWorldWorkspace.ScenePath("map_14_14");
            if (SceneManager.GetSceneByPath(path).isLoaded) Assert.Ignore("The lab is already open for editing.");
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                stream.MapNumber = 14;
                var entrance = WorldCoordinates.FromServer(742730, 742052, -4800); // Warp 28
                var lamp = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Light>())
                    .Single(source => source.type == LightType.Point && source.range > 30 &&
                        Vector3.Distance(source.transform.position, entrance) < 30);
                Assert.That(lamp.GetComponentInParent<Renderer>().bounds.Contains(lamp.transform.position));
                Assert.That(lamp.color.r, Is.GreaterThan(lamp.color.b));
                Assert.That(lamp.shadows, Is.EqualTo(LightShadows.Soft));
                projection.Configure(stream, false);
                projection.CacheLighting(scene);
                foreach (float x in new[] { 7417.3f, 7437.6f })
                foreach (float z in new[] { 7416f, 7446.6f })
                {
                    var corner = new Vector3(x, -49.9f, z);
                    Assert.That(Vector3.Distance(lamp.transform.position, corner), Is.LessThan(lamp.range));
                    stream.Anchor = corner;
                    LifecycleTest.Invoke(projection, "LateUpdate");
                    Assert.That(projection.Darkness, Is.EqualTo(1));
                    Assert.That(camera.clearFlags, Is.EqualTo(CameraClearFlags.SolidColor));
                }
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
                stream.Anchor = entrance;
                camera.transform.position = entrance + new Vector3(0, .5f, -2);
                camera.transform.LookAt(new Vector3(7427, -44, 7432));
                camera.fieldOfView = 70;
                LifecycleTest.Invoke(projection, "LateUpdate");
                var lit = CaptureLighting("time-lab");
                var shadows = lamp.shadows;
                lamp.shadows = LightShadows.None;
                var unshadowed = CaptureLighting("time-lab-no-shadows");
                lamp.enabled = false;
                var dark = CaptureLighting("time-lab-unlit");
                // The visible bulb itself is emissive in both images.
                int brighter = 0, shaded = 0;
                for (int i = 0; i < lit.Length; i++)
                {
                    if (lit[i].r > dark[i].r + 10) brighter++;
                    if (lit[i].r + 10 < unshadowed[i].r) shaded++;
                }
                Assert.That(brighter, Is.GreaterThan(lit.Length / 4));
                Assert.That(shaded, Is.GreaterThan(500));
                lamp.enabled = true;
                lamp.shadows = shadows;
                CheckTimeLabPlayerShadow(scene, entrance);
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
        }

        void CheckTimeLabPlayerShadow(Scene scene, Vector3 entrance)
        {
            var player = new GameObject("Lab visitor");
            SceneManager.MoveGameObjectToScene(player, scene);
            Physics.SyncTransforms();
            var above = entrance + new Vector3(3, 2, 5);
            Assert.True(Physics.Raycast(above, Vector3.down, out var floor, 10, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore));
            player.transform.position = floor.point;
            var avatar = player.AddComponent<NativeAvatarPreview>();
            var catalog = new CreationCatalog();
            int Choice(string part) => (int)catalog.Choices(part, 1)[0]["value"];
            avatar.Apply(CreationCatalog.Preview(new Network.CharacterCreation
            {
                Style = new Network.CharacterStyle { Gender = 1, FaceStyle = Choice("face"), HairStyle = Choice("hair") },
                UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes")
            }));
            Assert.True(avatar.IsReady, avatar.LastError);
            stream.Anchor = floor.point;
            camera.transform.position = floor.point + new Vector3(-1.7f, 2.4f, -3.2f);
            camera.transform.LookAt(floor.point + new Vector3(.3f, .65f, -.3f));
            camera.fieldOfView = 50;
            LifecycleTest.Invoke(projection, "LateUpdate");
            var shadow = CaptureLighting("time-lab-player-shadow");
            foreach (var part in player.GetComponentsInChildren<Renderer>())
                part.shadowCastingMode = ShadowCastingMode.Off;
            var reference = CaptureLighting("time-lab-player-no-shadow");
            int darker = 0;
            for (int i = 0; i < shadow.Length / 2; i++)
                if (shadow[i].r + 10 < reference[i].r) darker++;
            Assert.That(darker, Is.GreaterThan(150), "The avatar must cast a shadow on the floor.");
        }

        [TestCase("map_14_14", "larry-lab", 14)]
        [TestCase("map_14_01", "larry-junkyard", 0)]
        public void LarryQuestHeadUsesTheStandaloneModel(string tile, string capture, int map)
        {
            const string asset = "Assets/Environment/Props/Quest/QuestLarryHead/Prefabs/Larry3000Head.prefab";
            var head = AssetDatabase.LoadAssetAtPath<GameObject>(asset);
            var mesh = head.GetComponent<MeshFilter>().sharedMesh;
            Assert.IsNotNull(mesh);
            Assert.IsNull(head.GetComponentInChildren<SkinnedMeshRenderer>());
            Assert.That(mesh.bounds.min.y, Is.EqualTo(0).Within(.001f));
            Assert.That(mesh.bounds.size.y, Is.InRange(.4f, .5f));
            string path = EnvironmentWorldWorkspace.ScenePath(tile);
            if (SceneManager.GetSceneByPath(path).isLoaded) Assert.Ignore("The tile is already open for editing.");
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                var placed = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MeshFilter>())
                    .Single(filter => filter.sharedMesh == mesh);
                var renderer = placed.GetComponent<MeshRenderer>();
                Assert.AreEqual(asset, PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(placed));
                Assert.AreEqual(head.GetComponent<MeshRenderer>().sharedMaterial, renderer.sharedMaterial);
                Assert.IsNotNull(renderer.sharedMaterial.mainTexture);
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
                var center = renderer.bounds.center;
                stream.MapNumber = map;
                stream.Anchor = center;
                projection.Configure(stream, false);
                projection.CacheLighting(scene);
                camera.transform.position = center + (placed.transform.forward * 1.8f + placed.transform.up * .18f)
                    * mesh.bounds.size.y * placed.transform.lossyScale.y;
                camera.transform.LookAt(center);
                camera.fieldOfView = 48;
                camera.nearClipPlane = .03f;
                LifecycleTest.Invoke(projection, "LateUpdate");
                var pixels = CaptureLighting(capture);
                // In the bind pose the two shutters cover the pale blue lenses.
                // Check both lenses separately, away from the raised rim.
                foreach (int x in new[] { 290, 350 })
                {
                    int blue = 0;
                    for (int row = 193; row < 205; row++)
                    for (int col = x - 6; col < x + 6; col++)
                    {
                        var pixel = pixels[row * 640 + col];
                        if (pixel.b > 110 && pixel.b > pixel.r + 12) blue++;
                    }
                    Assert.That(blue, Is.GreaterThan(90), $"Closed lens at {x} in {tile}");
                }
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void NightSkyHidesTheSunAndHaloAboveTheHorizon(bool future)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Needs a graphics device.");
            var source = AssetDatabase.LoadAssetAtPath<Material>(future
                ? "Assets/World/Tiles/map_01_01/Skybox/TutorialSkybox.mat"
                : "Assets/Environment/Sky/Materials/PastSkybox.mat");
            var previous = RenderSettings.sun;
            stream.sun = targetOwner.AddComponent<Light>();
            stream.sun.type = LightType.Directional;
            try
            {
                RenderSettings.sun = stream.sun;
                camera.transform.position = stream.Anchor;
                camera.fieldOfView = 50;
                var area = future ? "future" : "darklands";
                var fog = future ? new Color32(92, 143, 31, 255) : new Color32(0, 100, 0, 255);
                var district = District(3, 3, 1, fog, Color.blue, Color.white, source);
                foreach (int hour in new[] { 0, 8 })
                {
                    projection.Entry.Clock.Synchronize(Network.ProtocolTravel.Words(hour * 60 * 5000, 0));
                    camera.transform.forward = new WorldDaylight(8, 7).Sun;
                    Apply(district);
                    var sky = cameraOwner.GetComponent<Skybox>().material;
                    sky.SetFloat("_CloudSpeed", 0);
                    sky.SetFloat("_Flare", 1);
                    Assert.True(projection.StreetLampsOn);
                    if (hour == 0)
                    {
                        // Exercise the fixed main light fallback as well as the moving sun at dawn.
                        sky.SetVector("_CycleSun", Vector4.zero);
                        stream.sun.transform.forward = -camera.transform.forward;
                    }
                    else Assert.Greater(sky.GetVector("_CycleSun").y, 0);

                    var night = CaptureLighting(area + (hour == 0 ? "-night" : "-dawn"));
                    sky.SetVector("_CycleSun", new Vector4(0, -1, 0, 1));
                    Assert.True(night.SequenceEqual(CaptureLighting()), $"Solar effect visible in {area} at {hour}h");
                }
            }
            finally { RenderSettings.sun = previous; }
        }

        [Test]
        public void SkySunTracksTheMainLight()
        {
            var sky = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Sky/Materials/PastSkybox.mat");
            Assert.False(ShaderUtil.ShaderHasError(sky.shader));
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
            var previous = RenderSettings.sun;
            stream.sun = targetOwner.AddComponent<Light>();
            stream.sun.type = LightType.Directional;
            try
            {
                RenderSettings.sun = stream.sun;
                camera.transform.position = stream.Anchor;
                // In this district even white clouds have a red channel at most .5.
                Apply(District(3, 3, 1, new Color(.25f, .55f, 1), Color.blue, Color.white, sky));
                // Exercise the authored sun used by the tutorial, independent of the world clock.
                var material = cameraOwner.GetComponent<Skybox>().material;
                material.SetVector("_CycleSun", Vector4.zero);
                material.SetFloat("_CloudSpeed", 0);
                camera.transform.rotation = Quaternion.LookRotation(new Vector3(-.894f, .309f, .325f));
                stream.sun.transform.forward = -camera.transform.forward;
                camera.fieldOfView = 45;
                const int width = 1304, height = 728;
                const int center = height / 2 * width + width / 2;
                Color32[] CaptureSky(string name = null) => CaptureLighting(name, width, height);
                var facingSun = CaptureSky("sun");
                stream.sun.transform.forward = new Vector3(0, -2, 1);
                var facingAway = CaptureSky();
                Assert.That(facingSun[center].r, Is.GreaterThan(220));
                Assert.That(facingAway[center].r, Is.LessThan(150));

                camera.transform.forward = -stream.sun.transform.forward;
                var detail = CaptureSky("sun-detail");
                Assert.That(detail[center].r, Is.EqualTo(255).Within(1));
                Assert.That(detail[center].g, Is.EqualTo(255).Within(1));
                Assert.That(detail[center].b, Is.EqualTo(255).Within(1));
                // The smaller disk keeps the pearl falloff while the outer
                // ring still peaks at 130 pixels when looking straight at it.
                int DiskPixel(int offset) => center + Mathf.RoundToInt(offset / 1.5f);
                for (int offset = -23; offset <= 23; offset++)
                    Assert.AreEqual(detail[center], detail[DiskPixel(offset)], $"Sun at x={offset}");
                var pearl = detail[DiskPixel(48)];
                Assert.That(pearl.r, Is.GreaterThan(pearl.g));
                Assert.That(pearl.b, Is.GreaterThan(pearl.r + 10));
                var halo = detail[center + 90];
                Assert.That(halo.g, Is.GreaterThan(halo.r + 15));
                Assert.That(halo.b, Is.GreaterThan(halo.g + 25));
                Assert.That(detail[center + 130].r, Is.GreaterThan(detail[center + 110].r + 10));
                Assert.That(detail[center + 130].r, Is.GreaterThan(detail[center + 145].r + 20));
                // Compare the upper-right ray with an unlit point at the same radius.
                Assert.That(detail[center + 57 * width + 73].r,
                    Is.GreaterThan(detail[center + 63 * width + 68].r + 8));

                stream.sun.transform.forward = Vector3.forward + Vector3.down;
                var clearSky = CaptureSky();
                int Glow(int offset) => detail[center + offset].r - clearSky[center + offset].r;
                Assert.That(Glow(55), Is.GreaterThan(Glow(105)));
                Assert.That(Glow(105), Is.GreaterThan(Glow(155)));
                Assert.That(Glow(155), Is.Positive);
                Assert.That(Glow(213), Is.Zero);
                stream.sun.transform.forward = -camera.transform.forward;
                stream.Anchor = camera.transform.position = new Vector3(4.5f * 512, 0, 6.5f * 512);
                Apply(District(4, 6, 0, Color.black, Color.black, Color.white, sky, SceneLighting(4, 6)));
                Assert.That(CaptureSky()[center].g, Is.LessThan(30));
            }
            finally { RenderSettings.sun = previous; }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void CloudsOccludeSunAndPlanet(bool future)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Needs a graphics device.");
            var source = AssetDatabase.LoadAssetAtPath<Material>(future
                ? "Assets/World/Tiles/map_01_01/Skybox/TutorialSkybox.mat"
                : "Assets/Environment/Sky/Materials/PastSkybox.mat");
            var previous = RenderSettings.sun;
            stream.sun = targetOwner.AddComponent<Light>();
            stream.sun.type = LightType.Directional;
            try
            {
                RenderSettings.sun = stream.sun;
                camera.transform.position = stream.Anchor;
                Apply(District(3, 3, 1, future ? new Color(.5f, .625f, .5f) : new Color(.32f, .57f, .8f),
                    Color.blue, Color.white, source));
                var sky = cameraOwner.GetComponent<Skybox>().material;
                // The following shots move the directional light through fixed cloud banks.
                sky.SetVector("_CycleSun", Vector4.zero);
                sky.SetFloat("_CloudSpeed", 0);
                var era = future ? "future" : "past";
                // On both skies the front cloud bank crosses the planet's centre
                // but leaves the green upper rim visible at this field of view.
                const int center = 180 * 640 + 320;
                const int rim = center + 39 * 640;
                camera.transform.forward = new Vector3(0, 8, 12);
                camera.fieldOfView = 42;
                stream.sun.transform.forward = Vector3.forward + Vector3.down;
                var planet = CaptureLighting(era + "-planet");
                sky.SetFloat("_FusionStarScale", 0);
                var clouds = CaptureLighting();
                Assert.AreEqual(clouds[center], planet[center], "Planet behind dense clouds");
                Assert.That(planet[rim].g, Is.GreaterThan(clouds[rim].g + 30), "Planet above clouds");

                // Aim through a different edge of the painted clouds in each era.
                const int covered = center - 5 * 640;
                const int clear = center + 18 * 640;
                camera.transform.forward = future ? new Vector3(-.894f, .309f, .325f) : new Vector3(0, .35f, 1);
                camera.fieldOfView = 32;
                clouds = CaptureLighting();
                stream.sun.transform.forward = -camera.transform.forward;
                var sun = CaptureLighting(era + "-sun");
                Assert.AreEqual(clouds[covered], sun[covered], "Sun behind dense clouds");
                Assert.That(sun[clear].r, Is.GreaterThan(clouds[clear].r + 80), "Sun above clouds");
                if (future)
                {
                    // Use the map_12_01 tint and a gap in the clouds near the left edge.
                    sky.SetColor("_Tint", new Color32(14, 148, 81, 255));
                    camera.fieldOfView = 45;
                    camera.transform.rotation = Quaternion.Euler(-24.9f, -67.6f, 0);
                    stream.sun.transform.forward = -camera.transform.TransformDirection(new Vector3(-.665f, 0, 1));
                    var edge = CaptureLighting("future-sun-wide", 1280, 698);
                    const int middle = 349 * 1280 + 80;
                    Assert.That(edge[middle].b, Is.EqualTo(255).Within(1));
                    Assert.That(edge[middle + 24], Is.EqualTo(edge[middle]));
                    Assert.That(edge[middle + 48].b, Is.LessThan(250));
                    Assert.That(edge[middle + 160].r, Is.LessThan(220));

                    // The Future sun has a small white core and a diffuse warm glow.
                    camera.transform.forward = -stream.sun.transform.forward;
                    sky.SetColor("_Tint", new Color(.5f, .625f, .5f));
                    var glow = CaptureLighting("future-sun-clear", 1304, 728);
                    const int origin = 364 * 1304 + 652;
                    Assert.That(glow[origin].b, Is.EqualTo(255).Within(1));
                    var warm = glow[origin + 80];
                    Assert.That(warm.r, Is.GreaterThan(warm.g + 10));
                    Assert.That(warm.g, Is.GreaterThan(warm.b + 10));
                    Assert.That(warm.r, Is.GreaterThan(glow[origin + 130].r));
                    Assert.That(glow[origin + 130].r, Is.GreaterThan(glow[origin + 210].r));
                }
            }
            finally { RenderSettings.sun = previous; }
        }

        Color32[] CaptureLighting(string name = null, int width = 640, int height = 360, Camera view = null)
        {
            if (!view) view = camera;
            var previous = RenderTexture.active;
            var previousTarget = view.targetTexture;
            var target = RenderTexture.GetTemporary(width, height, 24);
            Texture2D frame = null;
            bool asynchronous = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                view.targetTexture = target;
                view.Render();
                frame = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
                RenderTexture.active = target;
                frame.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0);
                if (name != null)
                {
                    Directory.CreateDirectory("Logs/GameplayRendering");
                    File.WriteAllBytes($"Logs/GameplayRendering/{name}.png", frame.EncodeToPNG());
                }
                return frame.GetPixels32();
            }
            finally
            {
                view.targetTexture = previousTarget;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(frame);
                ShaderUtil.allowAsyncCompilation = asynchronous;
            }
        }

        [Test]
        public void DangerGlassCannotObscureTheSignFromEitherSideOfTheApproach()
        {
            const string root = "Assets/Environment/StreetFurniture/Signs/Danger_Downtown/Materials/";
            var sign = AssetDatabase.LoadAssetAtPath<Material>(root + "Danger_Downtown.mat");
            var glass = AssetDatabase.LoadAssetAtPath<Material>(root + "Danger_Downtown_ColorBoxglass.mat");
            Assert.That(glass.GetFloat("_ZWrite"), Is.Zero);
            Assert.That(glass.renderQueue, Is.GreaterThan(sign.renderQueue));
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) return;
            string path = EnvironmentWorldWorkspace.ScenePath("map_05_04");
            if (SceneManager.GetSceneByPath(path).isLoaded) return;
            var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            var frame = new Texture2D(640, 360, TextureFormat.RGB24, false);
            var target = RenderTexture.GetTemporary(frame.width, frame.height, 24);
            var previous = RenderTexture.active;
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                var start = WorldCoordinates.FromServer(285356, 220953, -5036);
                var pole = scene.GetRootGameObjects().SelectMany(go => go.GetComponentsInChildren<MeshRenderer>())
                    .Where(renderer => renderer.sharedMaterial == sign)
                    .OrderBy(renderer => (renderer.bounds.center - start).sqrMagnitude).First();
                Assert.That(Vector3.Distance(pole.bounds.center, start), Is.LessThan(6));
                camera.targetTexture = target;
                camera.fieldOfView = 35;
                camera.farClipPlane = 120;
                var focus = pole.bounds.center + Vector3.up * (pole.bounds.extents.y * .66f);
                Directory.CreateDirectory("Logs/MigrationPreview");
                foreach (int side in new[] { -1, 0, 1 })
                {
                    camera.transform.position = start + new Vector3(side * 3, 1.65f, 0);
                    camera.transform.LookAt(focus);
                    camera.Render();
                    RenderTexture.active = target;
                    frame.ReadPixels(new Rect(0, 0, frame.width, frame.height), 0, 0);
                    frame.Apply();
                    File.WriteAllBytes($"Logs/MigrationPreview/danger-{side + 1}.png", frame.EncodeToPNG());
                    var panel = frame.GetPixels(305, 175, 30, 20);
                    Assert.That(panel.Count(c => c.r > .25f && c.g > .18f && c.b < .1f), Is.GreaterThan(120),
                        $"Missing yellow sign face at approach {side}");
                }
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                Object.DestroyImmediate(frame);
                RenderTexture.ReleaseTemporary(target);
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        [TestCase(2000)]
        [TestCase(2900)]
        [TestCase(3000)]
        public void OutlinesOnlyDarkenTheSelectedWorldSurfaces(int queue)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            const int width = 512, height = 256;
            var target = RenderTexture.GetTemporary(width, height, 24);
            var image = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            var world = new Material(Shader.Find("FFOne/NativeWorld")) { renderQueue = queue };
            world.SetVector("_Emission", new Vector4(.35f, .35f, .35f, 0));
            var terrain = new Material(Shader.Find("Hidden/FFOne/GroundBase"));
            var lamp = new GameObject("Test sun").AddComponent<Light>();
            lamp.type = LightType.Directional;
            var left = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var right = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var backdrop = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                // In the world, props are usually in front of previously drawn terrain.
                backdrop.GetComponent<Renderer>().sharedMaterial = terrain;
                backdrop.transform.position = camera.transform.position + Vector3.forward * 6;
                backdrop.transform.localScale = new Vector3(30, 30, 1);
                left.GetComponent<Renderer>().sharedMaterial = world;
                right.GetComponent<Renderer>().sharedMaterial = terrain;
                left.transform.position = camera.transform.position + new Vector3(-1, 0, 3);
                right.transform.position = camera.transform.position + new Vector3(1, 0, 3);
                camera.targetTexture = target;
                camera.allowMSAA = false;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.3f, .65f, .9f);
                Shader.SetGlobalVector("_FFWorldFog", Vector4.zero);
                Color32[] Draw(bool objects, bool ground)
                {
                    projection.ApplyGraphics(new Newtonsoft.Json.Linq.JObject
                    {
                        ["glow"] = false, ["ambient_occlusion"] = false,
                        ["outline_objects"] = objects, ["outline_ground"] = ground
                    });
                    camera.Render();
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                    image.Apply();
                    return image.GetPixels32();
                }

                var plain = Draw(false, false);
                foreach (var (objects, ground) in new[] { (true, false), (false, true), (true, true), (false, false) })
                {
                    var current = Draw(objects, ground);
                    int objectEdges = 0, terrainEdges = 0;
                    for (int i = 0; i < plain.Length; i++)
                    {
                        if (plain[i].r - current[i].r < 16) continue;
                        if (i % width < width / 2) objectEdges++;
                        else terrainEdges++;
                    }
                    Assert.That(objectEdges, objects ? Is.GreaterThan(80) : Is.Zero, "Object silhouette");
                    Assert.That(terrainEdges, ground ? Is.GreaterThan(80) : Is.Zero, "Terrain silhouette");
                }
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(left);
                Object.DestroyImmediate(right);
                Object.DestroyImmediate(backdrop);
                Object.DestroyImmediate(lamp.gameObject);
                Object.DestroyImmediate(world);
                Object.DestroyImmediate(terrain);
                Object.DestroyImmediate(image);
            }
        }

        [Test]
        public void IsometricSilhouetteTracksEquipmentWithoutCapturingMount()
        {
            var catalog = new CreationCatalog();
            int Choice(string part, int index = 0) => (int)catalog.Choices(part, 1)[index]["value"];
            var character = CreationCatalog.Preview(new Network.CharacterCreation
            {
                Style = new Network.CharacterStyle { FaceStyle = Choice("face"), HairStyle = Choice("hair") },
                UpperBodyId = Choice("shirt"), LowerBodyId = Choice("pants"), FootId = Choice("shoes")
            });
            var avatar = targetOwner.AddComponent<NativeAvatarPreview>();
            avatar.Apply(character);
            Assert.IsTrue(avatar.IsReady, avatar.LastError);
            Assert.IsTrue(avatar.SetPersonalVehicle(1), avatar.LastError);
            using var pass = new PlayerSilhouettePass();
            var bound = (System.Collections.Generic.IReadOnlyList<PlayerSilhouettePass.Part>)
                typeof(PlayerSilhouettePass).GetField("parts", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pass);
            void CheckParts()
            {
                Assert.That(avatar.DisplayedParts.Count, Is.GreaterThanOrEqualTo(5));
                CollectionAssert.AreEquivalent(avatar.DisplayedParts.SelectMany(p => p.GetComponentsInChildren<Renderer>(true))
                    .Where(r => r is MeshRenderer or SkinnedMeshRenderer)
                    .SelectMany(r => r.sharedMaterials.Select((surface, i) => (r, surface, i))),
                    bound.Select(p => (p.Renderer, p.Surface, p.Submesh)));
                foreach (var part in bound)
                    if (part.Surface && part.Surface.HasProperty("_GarmentWaist"))
                        Assert.GreaterOrEqual(part.VisiblePass, 0);
            }

            pass.Bind(avatar.PlayerAnimation.transform);
            CheckParts();
            character.Equipment[1].ItemId = Choice("shirt", 1);
            avatar.Apply(character);
            Assert.IsTrue(avatar.IsReady, avatar.LastError);
            pass.Bind(avatar.PlayerAnimation.transform);
            CheckParts();
            Assert.IsTrue(avatar.SetPersonalVehicle(0), avatar.LastError);
            CheckParts();
        }

        [TestCase(2000, false)]
        [TestCase(3000, false)]
        [TestCase(3000, true)]
        public void IsometricSilhouetteOnlyCoversTheHiddenPart(int queue, bool garment)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            const int size = 128;
            var previous = RenderTexture.active;
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            var target = RenderTexture.GetTemporary(size, size, 24);
            var image = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var rig = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var obstacle = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            var body = garment ? new Material(Shader.Find("FFOne/NativeToon")) : new Material(obstacle);
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                obstacle.SetColor("_BaseColor", Color.black);
                // Some foliage is depth-writing but drawn in the transparent queue.
                obstacle.SetFloat("_ZWrite", 1);
                obstacle.renderQueue = queue;
                rig.GetComponent<Renderer>().sharedMaterial = body;
                wall.GetComponent<Renderer>().sharedMaterial = obstacle;
                rig.layer = wall.layer = 31;
                rig.transform.position = camera.transform.position + Vector3.forward * 6;
                rig.transform.localScale = Vector3.one * 2;
                if (garment)
                {
                    // This corner is 3.5 cm closer to the camera in the colour pass.
                    var waist = rig.transform.position + new Vector3(1, 1, -1);
                    body.SetVector("_GarmentWaist", new Vector4(waist.x, waist.y, waist.z, 1));
                    body.SetFloat("_Comic", 0);
                    body.SetFloat("_Toon", 0);
                    body.SetFloat("_Outline", 0);
                    body.SetVector("_Color", Vector4.zero);
                    body.SetColor("_Emission", Color.red);
                    body.renderQueue = 2899;
                }
                else body.SetColor("_BaseColor", Color.red);
                wall.transform.position = camera.transform.position + new Vector3(-1, 0, 3);
                wall.transform.localScale = new Vector3(2, 3, 1);
                camera.targetTexture = target;
                camera.cullingMask = 1 << 31;
                camera.allowMSAA = false;
                camera.aspect = 1;
                WorldCameraProjection.Apply(camera);
                IsometricCamera.SetProjection(camera, true);
                camera.orthographicSize = 2;
                void Draw(Transform subject)
                {
                    projection.SetSilhouette(subject);
                    camera.Render();
                    RenderTexture.active = target;
                    image.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                }

                Draw(null);
                var exposed = image.GetPixel(80, 64);
                var seam = image.GetPixel(88, 88);
                var hidden = image.GetPixel(48, 64);
                var outside = image.GetPixel(20, 64);
                Assert.Greater(exposed.r, .8f);
                Assert.Greater(seam.r, .8f);
                Assert.Less(hidden.maxColorComponent, .1f);
                Draw(rig.transform);
                Assert.AreEqual(exposed, image.GetPixel(80, 64));
                Assert.AreEqual(seam, image.GetPixel(88, 88));
                Assert.AreEqual(outside, image.GetPixel(20, 64));
                var fill = image.GetPixel(48, 64);
                Assert.That(fill.b, Is.InRange(.35f, .9f));
                Assert.Less(fill.r, fill.b);
                var edge = image.GetPixel(32, 64);
                Assert.Greater(Mathf.Min(edge.r, edge.g, edge.b), .8f);
                Draw(null);
                Assert.AreEqual(hidden, image.GetPixel(48, 64));
            }
            finally
            {
                projection.SetSilhouette(null);
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(image);
                Object.DestroyImmediate(rig);
                Object.DestroyImmediate(wall);
                Object.DestroyImmediate(body);
                Object.DestroyImmediate(obstacle);
            }
        }

        [Test]
        public void FrameGenerationRequiresAStandaloneSwapChain()
        {
            Assert.True(WorldFrameGeneration.Available(0));
            Assert.False(WorldFrameGeneration.Available(1));
            Assert.False(WorldFrameGeneration.Available(2));
            Assert.False(WorldFrameGeneration.Available(3));
            Assert.False(WorldFrameGeneration.Available(-1));
        }

        [TestCase(1280, 720, false)]
        [TestCase(1264, 681, true)]
        [TestCase(1280, 720, true)]
        [TestCase(1264, 681, false)]
        public void WorldUpscalersPreserveVisibleColorAcrossModeChanges(int width, int height, bool glow)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            var target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.DefaultHDR);
            Texture2D pixel = null;
            var previous = RenderTexture.active;
            string activeUpscaler = null;
            void Observe(ScriptableRenderContext _, Camera current)
            {
                if (current == camera && RenderPipelineManager.currentPipeline is UniversalRenderPipeline urp)
                    activeUpscaler = urp.activeUpscalerName;
            }
            RenderPipelineManager.beginCameraRendering += Observe;
            try
            {
                projection.Configure(stream, false);
                stream.UsePipeline(AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/World/Settings/RenderPipeline.asset"));
                camera.targetTexture = target;
                camera.cullingMask = 0;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.2f, .8f, .3f);
                camera.Render();
                // Recreating URP in Edit Mode unloads assets referenced only by the call stack.
                pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                bool dlssAvailable = WorldUpscaling.Available(3);
                bool blue = false;
                foreach (int mode in new[] { 0, 3, 2, 1, 0 })
                foreach (int preset in mode == 0 ? new[] { 1 } : new[] { 1, 4, 2, 3, 0 })
                {
                    // A stored DLSS choice may be restored on a device which failed
                    // its output check. Verify the native fallback on that path too.
                    if (mode != 3 && !WorldUpscaling.Available(mode)) continue;
                    // Reopening settings queries support while the previous context
                    // is still live. The first draw must not just reuse its pixels.
                    if (mode == 3)
                    {
                        Assert.AreEqual(dlssAvailable, WorldUpscaling.Available(3));
                        blue = !blue;
                        camera.backgroundColor = new Color(.2f, .8f, blue ? .91f : .15f);
                    }
                    ApplyGraphics(new Newtonsoft.Json.Linq.JObject
                    {
                        ["upscaler"] = mode, ["upscale_preset"] = preset, ["glow"] = glow
                    });
                    for (int frame = 0; frame < (mode == 3 ? 7 : 3); frame++)
                    {
                        camera.Render();
                        RenderTexture.active = target;
                        pixel.ReadPixels(new Rect(target.width / 2, target.height / 2, 1, 1), 0, 0);
                        RenderTexture.active = previous;
                        Color color = pixel.GetPixel(0, 0);
                        if (frame == 0) Debug.Log($"World upscaler {mode}, preset {preset}, {width}x{height}, glow {glow}, color {color}");
                        Assert.That(color.g, Is.GreaterThan(.45f), $"Mode {mode}, preset {preset}, frame {frame}");
                        if (mode == 3 && frame == 6)
                            Assert.AreEqual(blue, color.b > .45f, $"Stale DLSS output after switching to preset {preset}");
                        if (mode == 2)
                            Assert.AreEqual(FSR3IUpscaler.registeredName, activeUpscaler, $"FSR3 preset {preset}, frame {frame}");
                        if (mode == 3 && dlssAvailable)
                            Assert.AreEqual(DLSSIUpscaler.registeredName, activeUpscaler, $"DLSS preset {preset}, frame {frame}");
                    }
                }
            }
            finally
            {
                RenderPipelineManager.beginCameraRendering -= Observe;
                RenderTexture.active = previous;
                camera.targetTexture = null;
                stream.ReleasePipeline();
                Object.DestroyImmediate(pixel);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [Test]
        public void WorldCameraKeepsUpscalingOnItsOwnProfileAndRestoresCameraSettingsOnDisable()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            var target = RenderTexture.GetTemporary(640, 360, 24);
            var source = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/World/Settings/RenderPipeline.asset");
            var data = camera.GetUniversalAdditionalCameraData();
            float originalScale = source.renderScale;
            bool originalMsaa = camera.allowMSAA, originalPost = data.renderPostProcessing;
            var rig = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            rig.transform.position = camera.transform.position + Vector3.forward * 6;
            var portrait = targetOwner.AddComponent<Camera>();
            PreviewRenderQuality.Configure(portrait);
            portrait.cullingMask = CameraLayers.PreviewMask;
            portrait.enabled = false;
            projection.Configure(stream, false);
            stream.UsePipeline(source);
            try
            {
                var runtime = (UniversalRenderPipelineAsset)QualitySettings.renderPipeline;
                for (int i = 0; i < source.upscalerOptions.Count; i++)
                    if (source.upscalerOptions[i]) Assert.AreNotSame(source.upscalerOptions[i], runtime.upscalerOptions[i]);
                camera.targetTexture = target;
                portrait.targetTexture = target;
                projection.SetSilhouette(rig.transform);
                projection.SetSpeedBlur(.45f);
                camera.Render();
                Assert.True(data.renderPostProcessing);
                projection.SetSpeedBlur(0);
                Assert.False(WorldUpscaling.Available(4));
                foreach (int mode in new[] { 1, 2, 3, 0, 1 })
                {
                    bool available = mode != 0 && WorldUpscaling.Available(mode);
                    ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["upscaler"] = mode, ["glow"] = false });
                    camera.Render();
                    Assert.That(runtime.renderScale, Is.EqualTo(available ? 2f / 3 : originalScale).Within(.0001f));
                    Assert.AreEqual(source.supportsHDR || available && mode == 2, runtime.supportsHDR);
                    Assert.AreEqual(available && mode >= 2 ? HDRColorBufferPrecision._64Bits : source.hdrColorBufferPrecision,
                        runtime.hdrColorBufferPrecision);
                    Assert.AreEqual(available || originalPost, data.renderPostProcessing);
                    Assert.AreEqual(originalMsaa && !(available && mode >= 2), camera.allowMSAA);
                    float scale = runtime.renderScale;
                    portrait.Render();
                    Assert.AreEqual(CameraType.Preview, portrait.cameraType);
                    Assert.False(portrait.GetUniversalAdditionalCameraData().renderPostProcessing);
                    Assert.True(portrait.allowMSAA);
                    Assert.AreEqual(scale, runtime.renderScale);
                    Assert.AreEqual(originalScale, source.renderScale);
                }
                LifecycleTest.Invoke(projection, "OnDisable");
                Assert.AreEqual(originalMsaa, camera.allowMSAA);
                Assert.AreEqual(originalPost, data.renderPostProcessing);
            }
            finally
            {
                camera.targetTexture = portrait.targetTexture = null;
                projection.SetSilhouette(null);
                stream.ReleasePipeline();
                Object.DestroyImmediate(rig);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [Test]
        public void NightTintFollowsDistrictBordersAndInteriorMapsWithoutGlow()
        {
            var tint = typeof(WorldCameraProjection).GetField("atmosphereTint", BindingFlags.Instance | BindingFlags.NonPublic);
            var effect = typeof(WorldCameraProjection).GetField("glow", BindingFlags.Instance | BindingFlags.NonPublic);
            projection.ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["glow"] = false });
            Color Sample(float x, float z)
            {
                camera.transform.position = new Vector3(x * 512, 0, z * 512);
                LifecycleTest.Invoke(projection, "LateUpdate");
                return (Color)tint.GetValue(projection);
            }
            var districts = new[] { (4, 6), (4, 7), (5, 6), (5, 7), (14, 14), (15, 9) };
            foreach (var (x, z) in districts)
                Apply(District(x, z, 1, Color.gray, Color.gray, Color.white, settings: SceneLighting(x, z)));
            Apply(District(6, 6, 1, Color.gray, Color.gray, Color.white));

            var night = Sample(4.5f, 6.5f);
            Assert.That(night.r, Is.InRange(.5f, .85f));
            Assert.That(Sample(4.5f, 7.5f), Is.EqualTo(night));
            Assert.That(Sample(5.5f, 6.5f), Is.EqualTo(night));
            Assert.That(Sample(5.5f, 7.5f), Is.EqualTo(night));
            Assert.That(Sample(6, 6.5f).r, Is.EqualTo((night.r + 1) / 2).Within(.001f));
            Assert.That(effect.GetValue(projection), Is.Not.Null);
            Assert.That(Sample(6.5f, 6.5f), Is.EqualTo(Color.white));
            Assert.That(effect.GetValue(projection), Is.Null);

            stream.MapNumber = 10; // Eddy's Lair
            Assert.That(Sample(6.5f, 6.5f).r, Is.InRange(.5f, .8f));
            stream.MapNumber = 7; // Mandark's House shares the outdoor tile.
            Assert.That(Sample(6.5f, 6.5f), Is.EqualTo(Color.white));
            stream.MapNumber = 127;
            Assert.That(Sample(15.5f, 9.5f).r, Is.EqualTo(.68f));
            stream.MapNumber = 151;
            Assert.That(Sample(15.5f, 9.5f), Is.EqualTo(Color.white));
        }

        [TestCase("map_12_01", .0036f)]
        [TestCase("map_12_14", 0f)]
        public void AdditiveSceneOwnsItsFogAndReadingItRestoresTheActiveScene(string id, float density)
        {
            var previous = SceneManager.GetActiveScene();
            string path = EnvironmentWorldWorkspace.ScenePath(id);
            var scene = SceneManager.GetSceneByPath(path);
            bool alreadyOpen = scene.isLoaded;
            if (!alreadyOpen) scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Additive);
            try
            {
                int z = id == "map_12_01" ? 1 : 14;
                var skybox = cameraOwner.GetComponent<Skybox>();
                var initial = skybox.material;
                projection.Configure(stream, false);
                projection.CacheLighting(scene);
                Assert.AreEqual(previous, SceneManager.GetActiveScene());
                camera.transform.position = new Vector3(12.5f * 512, 0, (z + .5f) * 512);
                stream.Anchor = camera.transform.position;
                LifecycleTest.Invoke(projection, "LateUpdate");
                Assert.That(skybox.material.GetFloat("_FusionStarScale"), Is.EqualTo(z == 1 ? 1f : .5f));
                Assert.That(camera.clearFlags, Is.EqualTo(CameraClearFlags.Skybox));
                Assert.AreEqual(previousFog, RenderSettings.fog);
                Assert.AreEqual(previousDensity, RenderSettings.fogDensity);
                Assert.That(projection.CameraLighting().Fog.w, Is.EqualTo(density).Within(.000001f));
                if (id == "map_12_01")
                {
                    Assert.That(projection.CameraLighting().Fog.y, Is.EqualTo(.5803922f).Within(.00001f));
                    Assert.That(camera.backgroundColor.r, Is.EqualTo(.29411766f).Within(.00001f));
                    Assert.That(projection.CameraLighting().Light.z,
                        Is.EqualTo(.5921569f * .6f + .4f).Within(.00001f));
                }
                // Edit Mode does not run the player's scene unload sequence.
                typeof(WorldCameraProjection).GetMethod("SceneUnloaded", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(projection, new object[] { scene });
                LifecycleTest.Invoke(projection, "LateUpdate");
                Assert.AreEqual(initial, skybox.material);
                Assert.That(projection.CameraLighting().Fog.w, Is.EqualTo(density).Within(.000001f));
            }
            finally
            {
                if (!alreadyOpen) EditorSceneManager.CloseScene(scene, true);
            }
        }

        [Test]
        public void CinematicCameraSamplesItsDongInsteadOfTheStreamingAnchor()
        {
            var cameraFog = new Color(.2f, .4f, .6f, 1);
            Apply(District(1, 1, .8f, cameraFog, Color.cyan, Color.green),
                District(3, 3, .3f, Color.red, Color.red, Color.red));
            Assert.That((Vector3)projection.CameraLighting().Fog, Is.EqualTo((Vector3)(Vector4)cameraFog));
            Assert.That(camera.backgroundColor, Is.EqualTo(Color.cyan));
            Assert.That(projection.CameraLighting().Light, Is.EqualTo(new Vector4(.4f, 1, .4f, 1)));
            Assert.That(projection.CameraLighting().Fog.w, Is.EqualTo(.004f).Within(.000001));
        }

        [Test]
        public void SkyFollowsTheAnchorAndNeverTintsSharedMaterials()
        {
            var future = AssetDatabase.LoadAssetAtPath<Material>("Assets/World/Tiles/map_01_01/Skybox/TutorialSkybox.mat");
            var past = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Sky/Materials/PastSkybox.mat");
            var futureTint = future.GetColor("_Tint");
            var pastTint = past.GetColor("_Tint");
            var skybox = cameraOwner.GetComponent<Skybox>();
            Apply(District(1, 1, .8f, Color.green, Color.cyan, Color.green, future),
                District(3, 3, .3f, Color.red, Color.red, Color.red, past));
            Assert.AreNotSame(past, skybox.material);
            Assert.That(skybox.material.GetFloat("_FusionStarScale"), Is.EqualTo(.5f));
            Assert.AreEqual(new Color(0, 1, 0, .85f), skybox.material.GetColor("_Tint"));
            stream.Anchor = camera.transform.position;
            LifecycleTest.Invoke(projection, "LateUpdate");
            Assert.AreNotSame(future, skybox.material);
            Assert.That(skybox.material.GetFloat("_FusionStarScale"), Is.EqualTo(1f));
            Assert.AreEqual(futureTint, future.GetColor("_Tint"));
            Assert.AreEqual(pastTint, past.GetColor("_Tint"));
        }

        [Test]
        public void CinematicHorizonRestoresTheLatestVisibilitySetting()
        {
            projection.ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["visibility"] = 0, ["glow"] = false });
            Assert.AreEqual(170f, camera.farClipPlane);
            projection.SetResidentHorizon(1100f);
            Assert.AreEqual(1100f, camera.farClipPlane);
            projection.ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["visibility"] = 5, ["glow"] = false });
            Assert.AreEqual(1100f, camera.farClipPlane);
            projection.SetResidentHorizon(WorldObjectRange.DefaultHorizon);
            Assert.AreEqual(WorldObjectRange.DefaultHorizon, camera.farClipPlane);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void GroveRidgeSurvivesCullingBeyondTheSceneryRange(bool tutorial)
        {
            stream.Tutorial = tutorial;
            stream.Anchor = camera.transform.position = Tutorial.TutorialController.StartPosition;
            // A point on the south ridge of map_11_01, 459 m from the first lesson.
            var ridge = new Vector3(5740, -41, 575);
            camera.transform.LookAt(ridge);
            camera.fieldOfView = 45;
            camera.aspect = 16f / 9;
            camera.farClipPlane = WorldCameraProjection.GameplayHorizon(5);
            Apply(District(11, 0, .81f, Color.green, Color.green, Color.white));

            var planes = GeometryUtility.CalculateFrustumPlanes(camera.cullingMatrix);
            Assert.True(GeometryUtility.TestPlanesAABB(planes, new Bounds(ridge, Vector3.one)));
            var beyond = camera.transform.position + camera.transform.forward * 500;
            Assert.False(GeometryUtility.TestPlanesAABB(planes, new Bounds(beyond, Vector3.one)));
            var clip = camera.projectionMatrix * camera.worldToCameraMatrix * new Vector4(ridge.x, ridge.y, ridge.z, 1);
            Assert.Less(clip.z, clip.w);
            Assert.AreEqual(340, camera.farClipPlane);
            Assert.AreEqual(340 * 340, projection.LightHorizonSquared);
            Assert.That(stream.FogHorizon, Is.InRange(386f, 387f));
            Assert.That(projection.CameraLighting().Fog.w,
                Is.EqualTo(Mathf.Sqrt(-Mathf.Log(.02f)) / stream.FogHorizon).Within(.000001f));
        }

        [TestCase(0, 170)]
        [TestCase(2.5f, 255)]
        [TestCase(3.75f, 367.5f)]
        [TestCase(5, 480)]
        [TestCase(10, 480)]
        public void TerrainRangeRespectsVisibilityAndResidentCells(float visibility, float expected)
        {
            camera.farClipPlane = WorldCameraProjection.GameplayHorizon(visibility);
            camera.fieldOfView = 45;
            camera.aspect = 32f / 9;
            Assert.AreEqual(expected, stream.TerrainHorizon);
            Assert.AreEqual(camera.farClipPlane, stream.FogHorizon);
            float radius = WorldStreamer.TileRadius(stream.TerrainHorizon, camera.fieldOfView, camera.aspect);
            Assert.GreaterOrEqual(radius, expected + 16);
            Assert.LessOrEqual(radius, WorldStreamer.MaximumViewRadius);
            stream.MapNumber = 75;
            Assert.AreEqual(camera.farClipPlane, stream.TerrainHorizon);
            stream.MapNumber = 0;
            camera.farClipPlane = 512;
            Assert.AreEqual(512, stream.TerrainHorizon);
            Assert.AreEqual(512, stream.FogHorizon);
        }

        [Test]
        public void SparseDistrictsBlendAtTheCameraAndRespectTheHorizon()
        {
            camera.transform.position = new Vector3(1024, 0, 1024);
            camera.farClipPlane = 340;
            Apply(District(1, 1, .2f, Color.red, Color.black, Color.red),
                District(2, 2, .8f, Color.blue, Color.white, Color.blue));
            Assert.AreEqual(new Vector3(.5f, 0, .5f), (Vector3)projection.CameraLighting().Fog);
            Assert.AreEqual(Color.gray, camera.backgroundColor);
            float minimum = Mathf.Sqrt(-Mathf.Log(.02f)) / stream.FogHorizon;
            Assert.That(projection.CameraLighting().Fog.w, Is.EqualTo(minimum).Within(.000001f));

            camera.transform.position = stream.Anchor;
            LifecycleTest.Invoke(projection, "LateUpdate");
            Assert.AreEqual(previousFog, RenderSettings.fog);
            Assert.AreEqual(Color.white, camera.backgroundColor);
            Assert.AreEqual(Vector4.zero, projection.CameraLighting().Fog);
        }

        [Test]
        public void DisablingTheWorldCameraRestoresThePreviousEnvironment()
        {
            var oldFog = new Vector4(.1f, .2f, .3f, .04f);
            var oldLight = new Vector4(.5f, .6f, .7f, 1);
            RenderSettings.fog = false;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogColor = Color.cyan;
            RenderSettings.fogDensity = .027f;
            camera.backgroundColor = Color.green;
            Shader.SetGlobalVector("_FFWorldFog", oldFog);
            Shader.SetGlobalVector("_FFWorldAmbienceLight", oldLight);
            Apply(District(1, 1, .8f, Color.red, Color.blue, Color.green));
            Assert.Greater(projection.CameraLighting().Fog.w, 0);
            Assert.False(RenderSettings.fog);
            Assert.AreEqual(oldFog, Shader.GetGlobalVector("_FFWorldFog"));
            Assert.AreEqual(oldLight, Shader.GetGlobalVector("_FFWorldAmbienceLight"));
            LifecycleTest.Invoke(projection, "OnDisable");
            Assert.Zero(projection.CameraLighting().Fog.w);
            Assert.False(RenderSettings.fog);
            Assert.AreEqual(FogMode.Linear, RenderSettings.fogMode);
            Assert.AreEqual(Color.cyan, RenderSettings.fogColor);
            Assert.That(RenderSettings.fogDensity, Is.EqualTo(.027f).Within(.000001f));
            Assert.AreEqual(Color.green, camera.backgroundColor);
            Assert.AreEqual(oldFog, Shader.GetGlobalVector("_FFWorldFog"));
            Assert.AreEqual(oldLight, Shader.GetGlobalVector("_FFWorldAmbienceLight"));
        }

        [TestCase(0f)]
        [TestCase(-1f)]
        public void UnfoggedDongHasNoFogAndLeavesSceneSettingsAlone(float depth)
        {
            Apply(District(1, 1, depth, Color.green, Color.white, Color.white));
            Assert.AreEqual(previousFog, RenderSettings.fog);
            Assert.AreEqual(previousDensity, RenderSettings.fogDensity);
            Assert.Zero(projection.CameraLighting().Fog.w);
        }

        [Test]
        public void TutorialSkyTintDoesNotBrightenWorldFog()
        {
            var rawFog = new Color(.1f, .3f, .5f, 1);
            var material = new Material(Shader.Find("Skybox/6 Sided"));
            try
            {
                var skybox = cameraOwner.GetComponent<Skybox>();
                skybox.material = material;
                var original = material.GetColor("_Tint");
                stream.Tutorial = true;
                var other = AssetDatabase.LoadAssetAtPath<Material>("Assets/Environment/Sky/Materials/PastSkybox.mat");
                Apply(District(1, 1, .5f, rawFog, Color.gray, Color.white),
                    District(3, 3, 1, Color.red, Color.green, Color.blue, other));
                Assert.Less(camera.projectionMatrix.m22, -1.00001f);
                Assert.That(RenderSettings.fogColor, Is.EqualTo(previousFogColor));
                Assert.That(projection.CameraLighting().Fog, Is.EqualTo(new Vector4(.1f, .3f, .5f, .0025f)));
                Assert.AreSame(material.shader, skybox.material.shader);
                Assert.AreNotSame(material, skybox.material);
                Assert.AreEqual(original, material.GetColor("_Tint"));
                var tint = skybox.material.GetColor("_Tint");
                Assert.That(tint.r, Is.EqualTo(.55f).Within(.000001f));
                Assert.That(tint.g, Is.EqualTo(.65f).Within(.000001f));
                Assert.That(tint.b, Is.EqualTo(.75f).Within(.000001f));
                Assert.That(tint.a, Is.EqualTo(.85f).Within(.000001f));
                LifecycleTest.Invoke(projection, "OnDisable");
                Assert.AreSame(material, skybox.material);
            }
            finally { Object.DestroyImmediate(material); }
        }

        [Test]
        public void InfectedWaterTintBelongsToTheTutorialStream()
        {
            var material = new Material(Shader.Find("FFOne/NativeWater"));
            var water = new GameObject("Tutorial water").AddComponent<MeshRenderer>();
            var other = new GameObject("Overworld water").AddComponent<MeshRenderer>();
            try
            {
                material.SetFloat("_InfectionPulse", 1);
                var previous = material.GetVector("_AerialTint");
                water.sharedMaterial = other.sharedMaterial = material;
                stream.Tutorial = true;
                WorldMaterialState.Prepare(water.gameObject, stream);
                var block = new MaterialPropertyBlock();
                water.GetPropertyBlock(block);
                Assert.AreEqual(new Vector4(.012f, .115f, .025f, 1), block.GetVector("_AerialTint"));
                WorldMaterialState.Prepare(other.gameObject, other.gameObject.AddComponent<WorldStreamer>());
                other.GetPropertyBlock(block);
                Assert.True(block.isEmpty);
                Assert.AreEqual(previous, material.GetVector("_AerialTint"));
            }
            finally
            {
                Object.DestroyImmediate(water.gameObject);
                Object.DestroyImmediate(other.gameObject);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void NativeContactShadingStaysStillBetweenWorldFrames()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            var previous = RenderTexture.active;
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            var target = RenderTexture.GetTemporary(320, 180, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, 4);
            var frame = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                material.SetColor("_BaseColor", Color.gray);
                floor.layer = box.layer = 31;
                floor.transform.position = camera.transform.position + new Vector3(0, -1.5f, 4);
                floor.transform.localScale = new Vector3(8, 1, 8);
                box.transform.position = camera.transform.position + new Vector3(0, -.5f, 3);
                floor.GetComponent<Renderer>().sharedMaterial = box.GetComponent<Renderer>().sharedMaterial = material;
                camera.cullingMask = 1 << 31;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.targetTexture = target;
                projection.Configure(stream, false);
                var graphics = new Newtonsoft.Json.Linq.JObject
                {
                    ["ambient_occlusion"] = true, ["glow"] = false, ["upscaler"] = 0
                };
                ApplyGraphics(graphics);
                var volume = cameraOwner.GetComponentInChildren<Volume>();
                Assert.True(volume.profile.TryGet<ScreenSpaceAmbientOcclusionVolumeOverride>(out var ao));
                Color32[] Draw()
                {
                    camera.Render();
                    RenderTexture.active = target;
                    frame.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                    return frame.GetPixels32();
                }
                int Changes(Color32[] a, Color32[] b)
                {
                    int count = 0;
                    for (int i = 0; i < a.Length; i++)
                        if (Mathf.Abs(a[i].r - b[i].r) > 1) count++;
                    return count;
                }
                var method = ao.method;
                ao.method = ScreenSpaceAmbientOcclusionNoiseMethod.BlueNoise;
                Draw();
                int blue = Changes(Draw(), Draw());
                ao.method = method;
                Draw();
                var stationary = Draw();
                int drift = Changes(stationary, Draw());
                graphics["ambient_occlusion"] = false;
                ApplyGraphics(graphics);
                int shaded = Changes(stationary, Draw());
                Debug.Log($"Native SSAO changed pixels: blue noise {blue}, world {drift}, disabling AO {shaded}");
                Assert.Greater(shaded, 20, "The contact shadow must still be visible.");
                Assert.Zero(drift);
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(frame);
                Object.DestroyImmediate(box);
                Object.DestroyImmediate(floor);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void CameraReleasesItsProfileEvenWhenTheVolumeIsDestroyedFirst()
        {
            var owner = new GameObject("Temporary world camera");
            try
            {
                owner.SetActive(false);
                var effects = owner.AddComponent<WorldCameraProjection>();
                effects.runInEditMode = true;
                owner.SetActive(true);
                effects.SetSpeedBlur(.45f);
                var volume = owner.GetComponentInChildren<Volume>();
                var profile = volume.profile;
                Assert.True(profile.TryGet<MotionBlur>(out var blur));

                Object.DestroyImmediate(volume.gameObject);
                effects.SetSpeedBlur(.2f);
                var replacement = owner.GetComponentInChildren<Volume>();
                Assert.True(replacement);
                Assert.AreSame(profile, replacement.profile);
                Assert.That(blur.intensity.value, Is.EqualTo(.2f));

                Object.DestroyImmediate(replacement.gameObject);
                Object.DestroyImmediate(effects);
                Assert.False(profile);
                Assert.False(blur);
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void AmbientOcclusionIsScopedToTheWorldCameraAndCanBeDisabled()
        {
            var graphics = new Newtonsoft.Json.Linq.JObject { ["ambient_occlusion"] = true, ["glow"] = false };
            projection.ApplyGraphics(graphics);
            var volume = cameraOwner.GetComponentInChildren<Volume>();
            Assert.True(volume.profile.TryGet<ScreenSpaceAmbientOcclusionVolumeOverride>(out var ao));
            Assert.True(ao.IsActive() && ao.afterOpaque);
            Assert.AreEqual(ScreenSpaceAmbientOcclusionNoiseMethod.InterleavedGradient, ao.method);
            var portrait = targetOwner.AddComponent<Camera>();
            int mask = 1 << volume.gameObject.layer;
            Assert.AreNotEqual(0, camera.GetUniversalAdditionalCameraData().volumeLayerMask & mask);
            Assert.Zero(portrait.GetUniversalAdditionalCameraData().volumeLayerMask & mask);
            Assert.AreEqual(1, volume.weight);
            graphics["ambient_occlusion"] = false;
            projection.ApplyGraphics(graphics);
            Assert.False(ao.IsActive());
            LifecycleTest.Invoke(projection, "OnDisable");
            Assert.False(volume.enabled);
            Assert.Zero(camera.GetUniversalAdditionalCameraData().volumeLayerMask & mask);
            LifecycleTest.Invoke(projection, "OnEnable");
            Assert.True(volume.enabled);
            Assert.That(cameraOwner.GetComponentsInChildren<Volume>(), Has.Length.EqualTo(1));
        }

        [TestCase(1, LightShadows.Hard, 1024, 2, 30)]
        [TestCase(2, LightShadows.Soft, 2048, 4, 50)]
        [TestCase(3, LightShadows.Soft, 4096, 4, 80)]
        public void WorldShadowsRespectGraphicsAndRestorePortraitLighting(int quality, LightShadows shadows,
            int resolution, int cascades, int distance)
        {
            stream.sun = targetOwner.AddComponent<Light>();
            stream.sun.type = LightType.Directional;
            stream.sun.shadows = LightShadows.None;
            var portrait = targetOwner.AddComponent<Camera>();
            PreviewRenderQuality.Configure(portrait);
            var data = camera.GetUniversalAdditionalCameraData();
            var previewData = portrait.GetUniversalAdditionalCameraData();
            projection.Configure(stream, false);
            var source = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/World/Settings/RenderPipeline.asset");
            var previous = QualitySettings.renderPipeline;
            var original = (source.mainLightShadowmapResolution, source.shadowCascadeCount, source.shadowDistance);
            var graphics = new Newtonsoft.Json.Linq.JObject { ["shadow"] = quality, ["glow"] = false };
            ApplyGraphics(graphics);
            stream.UsePipeline(source);
            var runtime = (UniversalRenderPipelineAsset)QualitySettings.renderPipeline;
            try
            {
                Assert.AreNotSame(source, runtime);
                Assert.True(data.renderShadows);
                Assert.False(previewData.renderShadows);
                Assert.AreEqual(shadows, stream.sun.shadows);
                Assert.AreEqual(resolution, runtime.mainLightShadowmapResolution);
                Assert.AreEqual(distance, runtime.shadowDistance);
                Assert.AreEqual(cascades, runtime.shadowCascadeCount);
                Assert.AreEqual(original, (source.mainLightShadowmapResolution, source.shadowCascadeCount, source.shadowDistance));

                graphics["shadow"] = 0;
                ApplyGraphics(graphics);
                Assert.False(data.renderShadows);
                Assert.AreEqual(LightShadows.None, stream.sun.shadows);
                LifecycleTest.Invoke(projection, "OnDisable");
                Assert.True(data.renderShadows);
                LifecycleTest.Invoke(projection, "OnEnable");
                Assert.False(data.renderShadows);
                graphics["shadow"] = 1;
                ApplyGraphics(graphics);
                Assert.True(data.renderShadows);
                Assert.False(previewData.renderShadows);
                Assert.AreEqual(30, runtime.shadowDistance);
                Assert.AreSame(runtime, QualitySettings.renderPipeline);
            }
            finally { stream.ReleasePipeline(); }
            Assert.False(runtime);
            Assert.AreEqual(previous, QualitySettings.renderPipeline);
        }

        [Test]
        public void SunDaylightUsesAuthoredStrengthAndOnlyFollowsTheCurrentView()
        {
            stream.sun = targetOwner.AddComponent<Light>();
            stream.sun.type = LightType.Directional;
            stream.sun.shadowStrength = .65f;
            var original = stream.sun.transform.rotation;
            var morning = new WorldDaylight(6.7f, 7);
            stream.SetSun(camera, morning, LightShadows.Soft);
            float strength = stream.sun.shadowStrength;
            Assert.That(strength, Is.InRange(.001f, .649f));
            var rotation = stream.sun.transform.rotation;
            Assert.AreNotEqual(original, rotation);
            stream.SetSun(camera, morning, LightShadows.Soft);
            Assert.AreEqual(strength, stream.sun.shadowStrength);
            var other = targetOwner.AddComponent<Camera>();
            stream.View = other;
            stream.ReleaseSun(camera);
            stream.SetSun(camera, default, LightShadows.None);
            Assert.AreEqual(rotation, stream.sun.transform.rotation);
            Assert.AreEqual(LightShadows.Soft, stream.sun.shadows);
            stream.SetSun(other, new WorldDaylight(23, 7), LightShadows.Soft);
            Assert.AreEqual(LightShadows.None, stream.sun.shadows);
            Assert.AreEqual(original, stream.sun.transform.rotation);
            stream.ReleaseSun(other);
            Assert.AreEqual(.65f, stream.sun.shadowStrength);
        }

        [Test]
        public void PavementRendersDistrictFogWithoutUrpFogKeywords()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            var previous = RenderTexture.active;
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            var target = RenderTexture.GetTemporary(64, 64, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var frame = new Texture2D(1, 1, TextureFormat.RGB24, false);
            var pavement = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var material = new Material(Shader.Find("FFOne/Pavement"));
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                RenderSettings.fog = false;
                pavement.layer = 31;
                pavement.transform.position = camera.transform.position + Vector3.forward * 100;
                pavement.transform.localScale = Vector3.one * 50;
                material.SetColor("_BaseColor", Color.red);
                pavement.GetComponent<Renderer>().sharedMaterial = material;
                camera.cullingMask = 1 << 31;
                camera.allowHDR = camera.allowMSAA = false;
                camera.targetTexture = target;
                Color Draw(float density)
                {
                    Apply(District(1, 1, density, Color.cyan, Color.black, Color.white));
                    camera.Render();
                    RenderTexture.active = target;
                    frame.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
                    return frame.GetPixel(0, 0);
                }
                Assert.Less(Draw(0).g, .3f);
                var fogged = Draw(6);
                Assert.Greater(fogged.g, .9f);
                Assert.Less(fogged.r, .1f);
                Assert.Less(Draw(0).g, .3f);
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(frame);
                Object.DestroyImmediate(pavement);
                Object.DestroyImmediate(material);
            }
        }

        [TestCase(1000f)]
        [TestCase(1f)]
        public void TerrainUsesWorldFogAcrossLayerPasses(float basemapDistance)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            var material = AssetDatabase.LoadAssetAtPath<Material>("Assets/World/Settings/Terrain.mat");
            Assert.That(material.shader.name, Is.EqualTo("FFOne/Ground"));
            var data = new TerrainData
            {
                heightmapResolution = 33, alphamapResolution = 32, baseMapResolution = 64,
                size = new Vector3(128, 1, 128)
            };
            var layers = new TerrainLayer[5];
            float previousCel = Shader.GetGlobalFloat("_FFOneCelShading");
            var previous = RenderTexture.active;
            var asyncCompilation = ShaderUtil.allowAsyncCompilation;
            var target = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Texture2D frame = null;
            GameObject ground = null;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                for (int i = 0; i < layers.Length; i++)
                    layers[i] = new TerrainLayer { diffuseTexture = Texture2D.grayTexture };
                data.terrainLayers = layers;
                // Left, centre and right exercise the first pass, a blend, and the additive pass alone.
                var weights = new float[32, 32, layers.Length];
                for (int z = 0; z < 32; z++)
                for (int x = 0; x < 32; x++)
                {
                    weights[z, x, 0] = x < 11 ? 1 : x < 21 ? .5f : 0;
                    weights[z, x, 4] = 1 - weights[z, x, 0];
                }
                data.SetAlphamaps(0, 0, weights);
                ground = Terrain.CreateTerrainGameObject(data);
                ground.layer = 31;
                ground.transform.position = new Vector3(704, 0, 704);
                var terrain = ground.GetComponent<Terrain>();
                terrain.materialTemplate = material;
                terrain.drawInstanced = true;
                terrain.basemapDistance = basemapDistance;
                terrain.Flush();
                camera.cullingMask = 1 << 31;
                camera.allowHDR = camera.allowMSAA = false;
                camera.targetTexture = target;
                camera.farClipPlane = 340;
                var fog = new Color(.16f, .6f, .87f);
                Color32[] Draw(float height, bool enabled)
                {
                    // Hold the footprint fixed as the camera recedes.
                    camera.fieldOfView = 2 * Mathf.Atan(55 / height) * Mathf.Rad2Deg;
                    camera.transform.SetPositionAndRotation(new Vector3(768, height, 768), Quaternion.Euler(90, 0, 0));
                    Apply(District(1, 1, enabled ? 1.6f : 0, fog, Color.red, Color.white));
                    // Terrain and world geometry must still agree without URP fog keywords.
                    RenderSettings.fog = false;
                    var request = new UnityEngine.Rendering.Universal.UniversalRenderPipeline.SingleCameraRequest { destination = target };
                    if (RenderPipeline.SupportsRenderRequest(camera, request)) RenderPipeline.SubmitRenderRequest(camera, request);
                    else camera.Render();
                    RenderTexture.active = target;
                    if (!frame) frame = new Texture2D(64, 1, TextureFormat.RGB24, false);
                    frame.ReadPixels(new Rect(0, 32, 64, 1), 0, 0);
                    return frame.GetPixels32();
                }

                foreach (float height in new[] { 95f, 315f, 430f })
                {
                    Shader.SetGlobalFloat("_FFOneCelShading", 0);
                    var clear = Draw(height, false);
                    var hazy = Draw(height, true);
                    Shader.SetGlobalFloat("_FFOneCelShading", 1);
                    var painted = Draw(height, false);
                    var paintedHazy = Draw(height, true);
                    float amount = 1 - Mathf.Exp(-Mathf.Pow(height * .008f, 2));
                    foreach (int x in new[] { 10, 32, 54 })
                    {
                        Assert.That(clear[x].b - clear[x].r, Is.LessThan(80), $"Clear pixel {x}");
                        Color32 expected = Color.Lerp(clear[x], fog, amount);
                        string sample = $"Pixel {x} at {height} m";
                        Assert.That(hazy[x].r, Is.EqualTo(expected.r).Within(6), sample);
                        Assert.That(hazy[x].g, Is.EqualTo(expected.g).Within(6), sample);
                        Assert.That(hazy[x].b, Is.EqualTo(expected.b).Within(6), sample);
                        Assert.That(painted[x], Is.Not.EqualTo(clear[x]), sample);
                        Color32 paintedExpected = Color.Lerp(painted[x], fog, amount);
                        Assert.That(paintedHazy[x].r, Is.EqualTo(paintedExpected.r).Within(6), sample);
                        Assert.That(paintedHazy[x].g, Is.EqualTo(paintedExpected.g).Within(6), sample);
                        Assert.That(paintedHazy[x].b, Is.EqualTo(paintedExpected.b).Within(6), sample);
                    }
                }
            }
            finally
            {
                Shader.SetGlobalFloat("_FFOneCelShading", previousCel);
                camera.targetTexture = null;
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                RenderTexture.active = previous;
                Object.DestroyImmediate(ground);
                Object.DestroyImmediate(data);
                foreach (var layer in layers) Object.DestroyImmediate(layer);
                Object.DestroyImmediate(frame);
                Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void PortraitCameraKeepsNeutralLightingBetweenWorldRenders()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            var portrait = targetOwner.AddComponent<Camera>();
            portrait.enabled = false;
            PreviewRenderQuality.Configure(portrait);
            portrait.transform.position = camera.transform.position;
            portrait.cullingMask = 1 << CameraLayers.Portrait;
            camera.cullingMask = 1 << 26;
            camera.allowHDR = false;
            var target = RenderTexture.GetTemporary(64, 64, 24);
            Texture2D pixel = null;
            var material = new Material(Shader.Find("FFOne/WorldTerrainGrass"));
            var oldTarget = RenderTexture.active;
            bool asynchronous = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                foreach (int layer in new[] { 26, CameraLayers.Portrait })
                {
                    var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    quad.transform.SetParent(targetOwner.transform, false);
                    quad.transform.position = camera.transform.position + Vector3.forward * 3;
                    quad.layer = layer;
                    quad.GetComponent<MeshRenderer>().sharedMaterial = material;
                }
                float Minimum(Color value) => Mathf.Min(value.r, Mathf.Min(value.g, value.b));
                Color Draw(Camera view)
                {
                    RenderPipeline.SubmitRenderRequest(view, new UniversalRenderPipeline.SingleCameraRequest { destination = target });
                    if (!pixel) pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                    RenderTexture.active = target;
                    pixel.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
                    return pixel.GetPixel(0, 0);
                }

                Apply(District(1, 1, 0, Color.black, Color.black, Color.green));
                var green = Draw(camera);
                Assert.That(green.g - green.r, Is.GreaterThan(.4f));
                Assert.That(Minimum(Draw(portrait)), Is.GreaterThan(.9f));
                Assert.That(Draw(camera), Is.EqualTo(green));
                Apply(District(1, 1, 200, Color.red, Color.black, Color.green));
                var red = Draw(camera);
                Assert.That(red.r - red.g, Is.GreaterThan(.8f));
                Assert.That(Minimum(Draw(portrait)), Is.GreaterThan(.9f));
                Assert.That(Draw(camera), Is.EqualTo(red));
                projection.enabled = false;
                Assert.That(Minimum(Draw(camera)), Is.GreaterThan(.9f));
                projection.enabled = true;
                Assert.That(Draw(camera), Is.EqualTo(red));
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = asynchronous;
                RenderTexture.active = oldTarget;
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(pixel);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [TestCase(2000)]
        [TestCase(3000)]
        public void PortraitCameraKeepsInkAtNativeResolution(int queue)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            var portrait = targetOwner.AddComponent<Camera>();
            PreviewRenderQuality.Configure(portrait);
            portrait.enabled = false;
            portrait.cullingMask = 1 << CameraLayers.Avatar;
            portrait.clearFlags = CameraClearFlags.SolidColor;
            portrait.backgroundColor = Color.black;
            var model = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            model.transform.SetParent(targetOwner.transform, false);
            model.transform.localPosition = Vector3.forward * 1.7f;
            model.layer = CameraLayers.Avatar;
            var material = new Material(Shader.Find("FFOne/NativeToon")) { renderQueue = queue };
            material.SetColor("_OutlineColor", Color.magenta);
            material.SetFloat("_Outline", .05f);
            model.GetComponent<Renderer>().sharedMaterial = material;
            float previous = Shader.GetGlobalFloat("_FFOneDisableToon");
            try
            {
                Shader.SetGlobalFloat("_FFOneDisableToon", 0);
                stream.UsePipeline(AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/World/Settings/RenderPipeline.asset"));
                var runtime = (UniversalRenderPipelineAsset)QualitySettings.renderPipeline;
                var native = CaptureLighting("preview-ink-" + queue, 128, 128, portrait);
                Assert.Greater(native.Count(c => c.r > 200 && c.g < 50 && c.b > 200), 100);
                runtime.renderScale = .5f;
                CollectionAssert.AreEqual(native, CaptureLighting(null, 128, 128, portrait));
            }
            finally
            {
                stream.ReleasePipeline();
                Shader.SetGlobalFloat("_FFOneDisableToon", previous);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void WorldCameraSwitchPreservesRenderedShadowAndPreviewLight()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            const int size = 128, center = size / 2 * size + size / 2;
            const int worldLayer = 26;
            var originalSun = RenderSettings.sun;
            // Leave headroom for the direct light above the scene's ambient probe.
            var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            material.SetColor("_BaseColor", new Color(.22f, .22f, .22f));
            var origin = new Vector3(768, 40, 768);
            var portrait = targetOwner.AddComponent<Camera>();
            PreviewRenderQuality.Configure(portrait);
            portrait.enabled = false;
            portrait.cullingMask = 1 << CameraLayers.Portrait;
            camera.cullingMask = 1 << worldLayer;
            foreach (var view in new[] { camera, portrait })
            {
                view.transform.SetPositionAndRotation(origin + Vector3.up * 8, Quaternion.Euler(90, 0, 0));
                view.orthographic = true;
                view.orthographicSize = 4;
                view.allowHDR = false;
                view.allowMSAA = false;
                view.clearFlags = CameraClearFlags.SolidColor;
                view.backgroundColor = Color.black;
            }

            Light Sun(int mask, Color color)
            {
                var sun = new GameObject("Directional light").AddComponent<Light>();
                sun.transform.SetParent(targetOwner.transform, true);
                sun.type = LightType.Directional;
                sun.cullingMask = mask;
                sun.intensity = 20;
                sun.color = color;
                sun.transform.forward = new Vector3(1, -1, 0);
                return sun;
            }
            try
            {
                foreach (int layer in new[] { worldLayer, CameraLayers.Portrait })
                {
                    var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
                    ground.layer = layer;
                    ground.transform.SetParent(targetOwner.transform, true);
                    ground.transform.position = origin;
                    ground.GetComponent<Renderer>().sharedMaterial = material;
                }
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                cube.transform.SetParent(targetOwner.transform, true);
                cube.transform.position = origin + new Vector3(-2, 2, 0);
                cube.layer = worldLayer;
                cube.GetComponent<Renderer>().sharedMaterial = material;
                stream.sun = Sun(CameraLayers.WorldMask, Color.red);
                Sun(CameraLayers.PreviewMask, Color.blue);
                RenderSettings.sun = stream.sun;
                projection.Configure(stream, false);
                var graphics = new Newtonsoft.Json.Linq.JObject { ["shadow"] = 1, ["glow"] = false, ["ambient_occlusion"] = false };
                ApplyGraphics(graphics);
                stream.UsePipeline(AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/World/Settings/RenderPipeline.asset"));
                var shadow = CaptureLighting("world-shadow", size, size)[center];
                var preview = CaptureLighting("preview-light", size, size, portrait)[center];
                var again = CaptureLighting("world-return", size, size)[center];
                graphics["shadow"] = 0;
                ApplyGraphics(graphics);
                var clear = CaptureLighting("world-shadow-off", size, size)[center];
                Assert.That(preview.b - preview.r, Is.GreaterThan(60));
                Assert.That(clear.r - clear.b, Is.GreaterThan(60));
                Assert.That(clear.r - shadow.r, Is.GreaterThan(40));
                Assert.That(again.r, Is.EqualTo(shadow.r).Within(2));
            }
            finally
            {
                RenderSettings.sun = originalSun;
                stream.ReleasePipeline();
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void CameraMasksIsolateTheSunFromPreviewAndShipLights()
        {
            var scene = EditorSceneManager.OpenPreviewScene("Assets/Scenes/Bootstrap/Main.unity");
            try
            {
                var roots = scene.GetRootGameObjects();
                var world = roots.SelectMany(root => root.GetComponentsInChildren<WorldStreamer>(true)).Single();
                var preview = roots.SelectMany(root => root.GetComponentsInChildren<Light>(true))
                    .Single(light => (light.cullingMask & CameraLayers.PreviewMask) != 0);
                Assert.True(world.sun.transform.IsChildOf(world.transform));
                Assert.AreEqual(CameraLayers.WorldMask, world.sun.cullingMask);
                Assert.AreEqual(CameraLayers.PreviewMask, preview.cullingMask);
                Assert.AreEqual(LightShadows.None, preview.shadows);
                Assert.Zero(preview.cullingMask & world.sun.cullingMask);
                Assert.Zero((preview.cullingMask | world.sun.cullingMask) & (1 << CameraLayers.Ship));
            }
            finally { EditorSceneManager.ClosePreviewScene(scene); }
        }

        [TestCase("10cc74a600637bc43a4b68a760711215", "SkinnedToonShading_blendSrcalphaInvsrcalpha")]
        [TestCase("4b1763be61e86304a95050d0e8c84f05", "SkinnedToonShading_blendSrcalphaInvsrcalpha_cullOff")]
        [TestCase("aefdecee4f3a5594a85f7842049a0bbf", "ToonShading_blendSrcalphaInvsrcalpha")]
        public void SavedToonMaterialRetainsTheExactSourceFogSelection(string guid, string sourceShader)
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
            Assert.That(material.shader.name, Is.EqualTo("FFOne/NativeToon"), sourceShader);
            Assert.That(material.GetFloat("_FixedFogMode"), Is.EqualTo(1), sourceShader);
        }

        [Test]
        public void UnblendedToonShaderDefaultsToFogOff()
        {
            var material = new Material(Shader.Find("FFOne/NativeToon"));
            try { Assert.That(material.GetFloat("_FixedFogMode"), Is.Zero); }
            finally { Object.DestroyImmediate(material); }
        }
    }
}

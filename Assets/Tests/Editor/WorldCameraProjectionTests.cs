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

        static (Vector2Int grid, float density, Color fog, Color sky, Color light, Material material) District(
            int x, int z, float depth, Color fog, Color sky, Color light, Material material = null) =>
            (new Vector2Int(x, z), depth * .005f, fog, sky, light, material);

        void Apply(params (Vector2Int grid, float density, Color fog, Color sky, Color light, Material material)[] districts)
        {
            projection.Configure(stream, stream.Tutorial);
            var samples = (System.Collections.IDictionary)typeof(WorldCameraProjection)
                .GetField("lighting", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(projection);
            foreach (var entry in districts)
                samples[entry.grid] = (entry.density, entry.fog, entry.sky, entry.light, default(Scene), entry.material);
            LifecycleTest.Invoke(projection, "LateUpdate");
        }

        [Test]
        public void GrassContactFollowsFeetAndRestoresOtherCameras()
        {
            var previous = Shader.GetGlobalVector("_FFGrassContact");
            var portrait = targetOwner.AddComponent<Camera>();
            Apply(District(3, 3, 0, Color.white, Color.white, Color.white));
            stream.Anchor += new Vector3(3, 1, 2);
            RenderCamera("BeforeRender", camera);
            Assert.AreEqual(new Vector4(1795, 1, 1794, 1), Shader.GetGlobalVector("_FFGrassContact"));
            RenderCamera("BeforeRender", portrait);
            Assert.AreEqual(Vector4.zero, Shader.GetGlobalVector("_FFGrassContact"));
            RenderCamera("AfterRender", portrait);
            RenderCamera("AfterRender", camera);
            Assert.AreEqual(previous, Shader.GetGlobalVector("_FFGrassContact"));
        }

        [Test]
        public void CaveLightFollowsThePlayerAndLeavesPortraitsAndOtherRoomsAlone()
        {
            var previous = Shader.GetGlobalVector("_FFWorldDarkness");
            var portrait = targetOwner.AddComponent<Camera>();
            stream.MapNumber = 130;
            stream.Anchor = WorldCoordinates.FromServer(749808, 653852, -7500);
            camera.transform.position = stream.Anchor;
            Apply(District(14, 12, 0, Color.white, Color.white, Color.white));
            Assert.AreEqual(1, projection.Darkness);
            Assert.AreEqual(CameraClearFlags.SolidColor, camera.clearFlags);
            RenderCamera("BeforeRender", camera);
            Assert.AreEqual(1, Shader.GetGlobalVector("_FFWorldDarkness").x);
            RenderCamera("BeforeRender", portrait);
            Assert.AreEqual(Vector4.zero, Shader.GetGlobalVector("_FFWorldDarkness"));
            RenderCamera("AfterRender", portrait);
            RenderCamera("AfterRender", camera);
            Assert.AreEqual(previous, Shader.GetGlobalVector("_FFWorldDarkness"));
            stream.Anchor -= Vector3.forward * 256;
            LifecycleTest.Invoke(projection, "LateUpdate");
            Assert.AreEqual(0, projection.Darkness);
            Assert.False(RenderSettings.fog);
            Assert.True(WorldCameraProjection.IsCave(new Vector3(15 * 512 + 442, -72, 13 * 512 + 409)));
            Assert.False(WorldCameraProjection.IsCave(new Vector3(15 * 512 + 17, -64, 13 * 512 + 470)));
            Assert.False(WorldCameraProjection.IsCave(new Vector3(2853, -50, 2209)));
            Assert.True(WorldCameraProjection.IsCave(new Vector3(596.12f, -133, 985.67f)));
            Assert.False(WorldCameraProjection.IsCave(new Vector3(564.31f, -91, 724.16f)));
            Assert.False(WorldCameraProjection.IsCave(new Vector3(907.65f, 10.43f, 715.58f)));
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
            projection.ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["shadow"] = 1 });
            projection.OfferPointShadow(nano);
            Assert.AreEqual(LightShadows.None, mushroom.shadows);
            Assert.AreEqual(LightShadows.Hard, nano.shadows);
            projection.ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["shadow"] = 0 });
            projection.OfferPointShadow(nano);
            projection.OfferPointShadow(mushroom);
            Assert.AreEqual(LightShadows.None, nano.shadows);
            Assert.AreEqual(LightShadows.None, mushroom.shadows);
            RenderCamera("BeforeRender", camera);
            Assert.AreEqual(new Vector4(0, 0, 1, 0), Shader.GetGlobalVector("_FFWorldDarkness"));
            RenderCamera("AfterRender", camera);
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
                // Keep both sight lines clear regardless of editor uptime.
                cameraOwner.GetComponent<Skybox>().material.SetFloat("_CloudSpeed", 0);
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
                // At 45 degrees the white centre extends 24 pixels and the ring peaks near 130.
                for (int offset = -23; offset <= 23; offset++)
                    Assert.AreEqual(detail[center], detail[center + offset], $"Sun at x={offset}");
                var pearl = detail[center + 48];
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
                Apply(District(4, 6, 0, Color.black, Color.black, Color.white, sky));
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

        Color32[] CaptureLighting(string name = null, int width = 640, int height = 360)
        {
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(width, height, 24);
            var frame = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
            bool asynchronous = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                camera.targetTexture = target;
                camera.Render();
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
                camera.targetTexture = null;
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

        [Test]
        public void OutlinesOnlyDarkenTheSelectedWorldSurfaces()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            const int width = 512, height = 256;
            var target = RenderTexture.GetTemporary(width, height, 24);
            var image = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            var world = new Material(Shader.Find("FFOne/NativeWorld"));
            world.SetVector("_Emission", new Vector4(.35f, .35f, .35f, 0));
            var terrain = new Material(Shader.Find("Hidden/FFOne/GroundBase"));
            var lamp = new GameObject("Test sun").AddComponent<Light>();
            lamp.type = LightType.Directional;
            var left = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var right = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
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
            var bound = (System.Collections.Generic.IReadOnlyList<(Renderer renderer, int count)>)
                typeof(PlayerSilhouettePass).GetField("parts", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(pass);
            void CheckParts()
            {
                Assert.That(avatar.DisplayedParts.Count, Is.GreaterThanOrEqualTo(5));
                CollectionAssert.AreEquivalent(avatar.DisplayedParts.SelectMany(p => p.GetComponentsInChildren<Renderer>(true))
                    .Where(r => r is MeshRenderer or SkinnedMeshRenderer), bound.Select(p => p.renderer));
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

        [TestCase(2000)]
        [TestCase(3000)]
        public void IsometricSilhouetteOnlyCoversTheHiddenPart(int queue)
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
            var body = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            var obstacle = new Material(body);
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                body.SetColor("_BaseColor", Color.red);
                obstacle.SetColor("_BaseColor", Color.black);
                // Some foliage is depth-writing but drawn in the transparent queue.
                obstacle.SetFloat("_ZWrite", 1);
                obstacle.renderQueue = queue;
                rig.GetComponent<Renderer>().sharedMaterial = body;
                wall.GetComponent<Renderer>().sharedMaterial = obstacle;
                rig.layer = wall.layer = 31;
                rig.transform.position = camera.transform.position + Vector3.forward * 6;
                rig.transform.localScale = Vector3.one * 2;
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
                var hidden = image.GetPixel(48, 64);
                var outside = image.GetPixel(20, 64);
                Assert.Greater(exposed.r, .8f);
                Assert.Less(hidden.maxColorComponent, .1f);
                Draw(rig.transform);
                Assert.AreEqual(exposed, image.GetPixel(80, 64));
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

        [TestCase(1280, 720, false)]
        [TestCase(1264, 681, true)]
        [TestCase(1280, 720, true)]
        [TestCase(1264, 681, false)]
        public void WorldUpscalersPreserveVisibleColorAcrossModeChanges(int width, int height, bool glow)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            var target = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.DefaultHDR);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            var previous = RenderTexture.active;
            try
            {
                camera.targetTexture = target;
                camera.cullingMask = 0;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.2f, .8f, .3f);
                camera.Render();
                foreach (int mode in new[] { 0, 3, 2, 1, 0 })
                foreach (int preset in mode == 0 ? new[] { 1 } : new[] { 1, 4, 2, 3, 0 })
                {
                    // A stored DLSS choice may be restored on a device which failed
                    // its output check. Verify the native fallback on that path too.
                    if (mode != 3 && !WorldUpscaling.Available(mode)) continue;
                    projection.ApplyGraphics(new Newtonsoft.Json.Linq.JObject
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
                    }
                }
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                Object.DestroyImmediate(pixel);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        [Test]
        public void WorldCameraRestoresScaleMsaaAndPostProcessingAfterRendering()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            var target = RenderTexture.GetTemporary(640, 360, 24);
            var asset = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            var data = camera.GetUniversalAdditionalCameraData();
            float originalScale = asset.renderScale;
            bool originalMsaa = camera.allowMSAA, originalPost = data.renderPostProcessing;
            var rig = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            rig.transform.position = camera.transform.position + Vector3.forward * 6;
            float scale = 0;
            bool post = false, msaa = false;
            void Observe(ScriptableRenderContext _, Camera current)
            {
                if (current != camera) return;
                scale = asset.renderScale;
                post = data.renderPostProcessing;
                msaa = current.allowMSAA;
            }
            RenderPipelineManager.beginCameraRendering += Observe;
            try
            {
                camera.targetTexture = target;
                projection.SetSilhouette(rig.transform);
                projection.SetSpeedBlur(.45f);
                camera.Render();
                Assert.True(post);
                projection.SetSpeedBlur(0);
                Assert.False(WorldUpscaling.Available(4));
                for (int mode = 1; mode <= 3; mode++)
                {
                    bool available = WorldUpscaling.Available(mode);
                    Debug.Log($"World upscaler {mode} available: {available}");
                    projection.ApplyGraphics(new Newtonsoft.Json.Linq.JObject { ["upscaler"] = mode, ["glow"] = false });
                    camera.Render();
                    Assert.That(scale, Is.EqualTo(available ? 2f / 3 : originalScale).Within(.0001f));
                    Assert.AreEqual(available || originalPost, post);
                    Assert.AreEqual(originalMsaa && !(available && mode >= 2), msaa);
                    Assert.AreEqual(originalScale, asset.renderScale);
                    Assert.AreEqual(originalMsaa, camera.allowMSAA);
                    Assert.AreEqual(originalPost, data.renderPostProcessing);
                }
            }
            finally
            {
                RenderPipelineManager.beginCameraRendering -= Observe;
                camera.targetTexture = null;
                projection.SetSilhouette(null);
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
            var districts = new[] { (4, 6), (4, 7), (5, 6), (5, 7), (6, 6) };
            foreach (var (x, z) in districts)
                Apply(District(x, z, 1, Color.gray, Color.gray, Color.white));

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
                Assert.AreEqual(density > 0, RenderSettings.fog);
                Assert.That(RenderSettings.fogDensity, Is.EqualTo(density).Within(.000001f));
                Assert.That(Shader.GetGlobalVector("_FFWorldFog").w, Is.EqualTo(density).Within(.000001f));
                if (id == "map_12_01")
                {
                    Assert.That(RenderSettings.fogColor.g, Is.EqualTo(.5803922f).Within(.00001f));
                    Assert.That(camera.backgroundColor.r, Is.EqualTo(.29411766f).Within(.00001f));
                    Assert.That(Shader.GetGlobalVector("_FFWorldAmbienceLight").z,
                        Is.EqualTo(.5921569f * .6f + .4f).Within(.00001f));
                }
                // Edit Mode does not run the player's scene unload sequence.
                typeof(WorldCameraProjection).GetMethod("SceneUnloaded", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(projection, new object[] { scene });
                LifecycleTest.Invoke(projection, "LateUpdate");
                Assert.AreEqual(initial, skybox.material);
                Assert.That(RenderSettings.fogDensity, Is.EqualTo(density).Within(.000001f));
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
            Assert.That(RenderSettings.fogColor, Is.EqualTo(cameraFog));
            Assert.That(camera.backgroundColor, Is.EqualTo(Color.cyan));
            Assert.That(Shader.GetGlobalVector("_FFWorldAmbienceLight"), Is.EqualTo(new Vector4(.4f, 1, .4f, 1)));
            Assert.That(Shader.GetGlobalVector("_FFWorldFog").w, Is.EqualTo(.004f).Within(.000001));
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

        [Test]
        public void SparseDistrictsBlendAtTheCameraAndRespectTheHorizon()
        {
            camera.transform.position = new Vector3(1024, 0, 1024);
            camera.farClipPlane = 340;
            Apply(District(1, 1, .2f, Color.red, Color.black, Color.red),
                District(2, 2, .8f, Color.blue, Color.white, Color.blue));
            Assert.AreEqual(new Color(.5f, 0, .5f), RenderSettings.fogColor);
            Assert.AreEqual(Color.gray, camera.backgroundColor);
            float minimum = Mathf.Sqrt(-Mathf.Log(.02f)) / camera.farClipPlane;
            Assert.That(RenderSettings.fogDensity, Is.EqualTo(minimum).Within(.000001f));
            Assert.That(Shader.GetGlobalVector("_FFWorldFog").w, Is.EqualTo(minimum).Within(.000001f));

            camera.transform.position = stream.Anchor;
            LifecycleTest.Invoke(projection, "LateUpdate");
            Assert.False(RenderSettings.fog);
            Assert.AreEqual(Color.white, camera.backgroundColor);
            Assert.AreEqual(Vector4.zero, Shader.GetGlobalVector("_FFWorldFog"));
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
            Assert.True(RenderSettings.fog);
            LifecycleTest.Invoke(projection, "OnDisable");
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
        public void UnfoggedDongDisablesBothUnityAndNativeShaderFog(float depth)
        {
            Apply(District(1, 1, depth, Color.green, Color.white, Color.white));
            Assert.That(RenderSettings.fog, Is.False);
            Assert.That(RenderSettings.fogDensity, Is.Zero);
            Assert.That(Shader.GetGlobalVector("_FFWorldFog").w, Is.Zero);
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
                Assert.That(RenderSettings.fogColor, Is.EqualTo(rawFog));
                Assert.That(Shader.GetGlobalVector("_FFWorldFog"), Is.EqualTo(new Vector4(.1f, .3f, .5f, .0025f)));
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
        public void AmbientOcclusionIsScopedToTheWorldCameraAndCanBeDisabled()
        {
            var graphics = new Newtonsoft.Json.Linq.JObject { ["ambient_occlusion"] = true, ["glow"] = false };
            projection.ApplyGraphics(graphics);
            var volume = cameraOwner.GetComponent<Volume>();
            Assert.True(volume.profile.TryGet<UnityEngine.Rendering.Universal.ScreenSpaceAmbientOcclusionVolumeOverride>(out var ao));
            Assert.True(ao.IsActive() && ao.afterOpaque);
            Assert.AreEqual(0, volume.weight);
            RenderCamera("BeforeRender", camera);
            Assert.AreEqual(1, volume.weight);
            RenderCamera("AfterRender", camera);
            Assert.AreEqual(0, volume.weight);
            graphics["ambient_occlusion"] = false;
            projection.ApplyGraphics(graphics);
            Assert.False(ao.IsActive());
            Assert.That(cameraOwner.GetComponents<Volume>(), Has.Length.EqualTo(1));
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
            portrait.enabled = false;
            projection.Configure(stream, false);
            var pipeline = (UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
            var previous = (pipeline.mainLightShadowmapResolution, pipeline.shadowCascadeCount, pipeline.shadowDistance);
            var graphics = new Newtonsoft.Json.Linq.JObject { ["shadow"] = quality, ["glow"] = false };
            projection.ApplyGraphics(graphics);
            RenderCamera("BeforeRender", portrait);
            Assert.That(stream.sun.shadows, Is.EqualTo(LightShadows.None));
            RenderCamera("AfterRender", portrait);
            RenderCamera("BeforeRender", camera);
            Assert.That(stream.sun.shadows, Is.EqualTo(shadows));
            Assert.That(pipeline.mainLightShadowmapResolution, Is.EqualTo(resolution));
            Assert.That(pipeline.shadowDistance, Is.EqualTo(distance));
            Assert.That(pipeline.shadowCascadeCount, Is.EqualTo(cascades));
            RenderCamera("AfterRender", camera);
            Assert.That((pipeline.mainLightShadowmapResolution, pipeline.shadowCascadeCount, pipeline.shadowDistance), Is.EqualTo(previous));
            Assert.That(stream.sun.shadows, Is.EqualTo(LightShadows.None));
            graphics["shadow"] = 0;
            projection.ApplyGraphics(graphics);
            var cameraData = camera.GetUniversalAdditionalCameraData();
            Assert.True(cameraData.renderShadows);
            RenderCamera("BeforeRender", camera);
            Assert.False(cameraData.renderShadows);
            Assert.That(stream.sun.shadows, Is.EqualTo(LightShadows.None));
            RenderCamera("AfterRender", camera);
            Assert.True(cameraData.renderShadows);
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
            var frame = new Texture2D(64, 1, TextureFormat.RGB24, false);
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
                    frame.ReadPixels(new Rect(0, 32, 64, 1), 0, 0);
                    return frame.GetPixels32();
                }

                foreach (float height in new[] { 95f, 315f })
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
        public void PortraitCameraDisablesWorldFogAndTintAndRestoresBothUniforms()
        {
            Apply(District(1, 1, .6f, Color.green, Color.gray, Color.white));
            var portrait = targetOwner.AddComponent<Camera>(); portrait.enabled = false;
            var previous = new Vector4(.1f, .2f, .3f, .4f);
            Shader.SetGlobalVector("_FFWorldFog", previous);
            var light = new Vector4(.6f, .8f, .7f, 1);
            Shader.SetGlobalVector("_FFWorldAmbienceLight", light);
            RenderCamera("BeforeRender", portrait);
            Assert.That(Shader.GetGlobalVector("_FFWorldFog").w, Is.Zero);
            Assert.That(Shader.GetGlobalVector("_FFWorldAmbienceLight"), Is.EqualTo(Vector4.one));
            RenderCamera("AfterRender", portrait);
            Assert.That(Shader.GetGlobalVector("_FFWorldAmbienceLight"), Is.EqualTo(light));
            Assert.That(Shader.GetGlobalVector("_FFWorldFog"), Is.EqualTo(previous));
            // Offscreen portraits can render before the next LateUpdate, while
            // the global uniform still contains the previous frame's world fog.
            camera.transform.position = stream.Anchor;
            RenderCamera("BeforeRender", portrait);
            Assert.That(Shader.GetGlobalVector("_FFWorldFog").w, Is.Zero);
            Assert.That(Shader.GetGlobalVector("_FFWorldAmbienceLight"), Is.EqualTo(Vector4.one));
            RenderCamera("AfterRender", portrait);
            Assert.That(Shader.GetGlobalVector("_FFWorldAmbienceLight"), Is.EqualTo(light));
            Assert.That(Shader.GetGlobalVector("_FFWorldFog"), Is.EqualTo(previous));
            RenderCamera("BeforeRender", camera);
            Assert.That(Shader.GetGlobalVector("_FFWorldFog").w, Is.EqualTo(.003f).Within(.000001));
            RenderCamera("AfterRender", camera);
            Assert.That(Shader.GetGlobalVector("_FFWorldFog"), Is.EqualTo(previous));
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

        void RenderCamera(string method, Camera view) => typeof(WorldCameraProjection)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(projection, new object[] { default(ScriptableRenderContext), view });
    }
}

using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.SceneManagement;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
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
            RenderCamera("BeforeRender", camera);
            Assert.That(stream.sun.shadows, Is.EqualTo(LightShadows.None));
            RenderCamera("AfterRender", camera);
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

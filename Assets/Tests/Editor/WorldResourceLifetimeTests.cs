using System.Collections;
using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TestTools;

namespace FFOne.Tests
{
    public sealed class WorldResourceLifetimeTests
    {
        [TestCase(true)]
        [TestCase(false)]
        public void ReplacingAndRemovingWorldPipelinePreservesSourceOptions(bool active)
        {
            var previous = QualitySettings.renderPipeline;
            var source = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>("Assets/World/Settings/RenderPipeline.asset");
            var originals = source.upscalerOptions.Where(option => option).ToArray();
            Assert.IsNotEmpty(originals);
            var owner = new GameObject("Pipeline preview");
            try
            {
                owner.SetActive(active);
                var stream = owner.AddComponent<WorldStreamer>();
                stream.UsePipeline(source);
                var first = (UniversalRenderPipelineAsset)QualitySettings.renderPipeline;
                var firstCopies = first.upscalerOptions.Where(option => option).ToArray();
                Assert.AreNotSame(source, first);
                Assert.IsFalse(firstCopies.Intersect(originals).Any());
                stream.UsePipeline(source);
                var second = (UniversalRenderPipelineAsset)QualitySettings.renderPipeline;
                var secondCopies = second.upscalerOptions.Where(option => option).ToArray();
                Assert.IsFalse(first);
                Assert.IsFalse(firstCopies.Any(option => option));
                Assert.IsTrue(second);

                // Replacing a setting externally must neither leak the copy nor destroy the borrowed asset.
                second.upscalerOptions[0] = originals[0];
                Object.DestroyImmediate(owner);
                Assert.AreSame(previous, QualitySettings.renderPipeline);
                Assert.IsFalse(second);
                Assert.IsFalse(secondCopies.Any(option => option));
                Assert.IsTrue(source && originals.All(option => option));
            }
            finally
            {
                if (owner) Object.DestroyImmediate(owner);
                if (QualitySettings.renderPipeline != previous) QualitySettings.renderPipeline = previous;
            }
        }

        [Test]
        public void RemovingPreviewCameraReleasesItsPassMaterialsAndProfile()
        {
            static T Field<T>(object target, string name) =>
                (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(target);

            var owner = new GameObject("Camera preview");
            try
            {
                var projection = owner.AddComponent<WorldCameraProjection>();
                projection.ApplyGraphics(new JObject { ["glow"] = true });
                projection.SetSilhouette(owner.transform);
                projection.SetSpeedBlur(.45f);
                var volume = owner.GetComponentInChildren<Volume>();
                var profile = volume.profile;
                Assert.IsTrue(profile.TryGet<MotionBlur>(out var blur));
                var glow = Field<Material>(Field<WorldGlowPass>(projection, "glow"), "material");
                var silhouette = Field<Material>(Field<PlayerSilhouettePass>(projection, "silhouette"), "material");
                Assert.IsTrue(glow && silhouette);

                Object.DestroyImmediate(owner);
                Assert.IsFalse(glow);
                Assert.IsFalse(silhouette);
                Assert.IsFalse(profile);
                Assert.IsFalse(blur);
            }
            finally { if (owner) Object.DestroyImmediate(owner); }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void NeighborWaterReleasesOnlyItsMaterialCopies(bool active)
        {
            var source = new Material(Shader.Find("FFOne/NativeWater")) { enableInstancing = true };
            var owner = new GameObject("Neighbor water");
            try
            {
                owner.SetActive(active);
                var renderer = owner.AddComponent<MeshRenderer>();
                renderer.sharedMaterials = new[] { source, null, source };
                WorldNeighborWater.DisableInstancing(owner);
                var copies = renderer.sharedMaterials;
                Assert.IsFalse(copies[0].enableInstancing);
                Assert.IsFalse(copies[1]);
                Assert.IsFalse(copies[2].enableInstancing);
                Assert.IsTrue(source.enableInstancing);
                WorldNeighborWater.DisableInstancing(owner);
                CollectionAssert.AreEqual(copies, renderer.sharedMaterials);

                Object.DestroyImmediate(owner);
                Assert.IsFalse(copies[0]);
                Assert.IsFalse(copies[2]);
                Assert.IsTrue(source && source.enableInstancing);
            }
            finally
            {
                if (owner) Object.DestroyImmediate(owner);
                Object.DestroyImmediate(source);
            }
        }

        [Test]
        public void RemovingNeverActivatedNanoReleasesTheModelRequest()
        {
            var owner = new GameObject("Nano preview");
            try
            {
                owner.SetActive(false);
                var nano = owner.AddComponent<WorldNanoCompanion>();
                nano.InitializeResident(null, 1, error => Assert.Fail(error));
                nano.SetNano(1);
                var request = (NativeModelAssets.Request)typeof(WorldNanoCompanion)
                    .GetField("request", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(nano);
                var source = request.asset;
                Assert.IsTrue(source);
                Object.DestroyImmediate(owner);
                Assert.IsNull(request.asset);
                Assert.IsTrue(source);
            }
            finally { if (owner) Object.DestroyImmediate(owner); }
        }

        [UnityTest]
        public IEnumerator DisablingDistrictCaptureRestoresOnlyItsOwnTarget()
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("Needs a graphics device.");
            yield return new EnterPlayMode();
            var owner = new GameObject("District camera");
            var previous = new RenderTexture(16, 16, 0);
            try
            {
                var camera = owner.AddComponent<Camera>();
                camera.enabled = false;
                camera.targetTexture = previous;
                var capture = owner.AddComponent<WorldDistrictSmoke>();
                capture.BeginCapture(camera);
                var first = camera.targetTexture;
                Assert.IsTrue(first.IsCreated());
                capture.enabled = false;
                Assert.AreSame(previous, camera.targetTexture);
                Assert.IsFalse(first.IsCreated());
                yield return null;
                Assert.IsFalse(first);
                Assert.IsTrue(previous);

                capture.enabled = true;
                capture.BeginCapture(camera);
                var second = camera.targetTexture;
                camera.targetTexture = null;
                Object.Destroy(capture);
                yield return null;
                yield return null;
                Assert.IsNull(camera.targetTexture);
                Assert.IsFalse(second);
                Assert.IsTrue(previous);
            }
            finally
            {
                Object.Destroy(owner);
                previous.Release();
                Object.Destroy(previous);
            }
        }

        [UnityTearDown]
        public IEnumerator ExitPlayer()
        {
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
    }
}

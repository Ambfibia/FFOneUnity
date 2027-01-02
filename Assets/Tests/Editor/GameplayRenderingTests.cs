using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class GameplayRenderingTests
    {
        [Test]
        public void WindowsWorldUsesTheSameForwardPlusBindingsAsTheFrontend()
        {
            // The streamed world pipeline is loaded separately from the player settings.
            // A Forward renderer left the bundled terrain and toon shaders unbound on Vulkan.
            foreach (var path in new[] { "Assets/Settings/Rendering/PC_RPAsset.asset", "Assets/World/Settings/RenderPipeline.asset" })
            {
                var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(path);
                Assert.That(pipeline, Is.Not.Null, path);
                Assert.That(pipeline.supportsAdditionalLightShadows, Is.True, path);
                var renderer = pipeline.rendererDataList[0] as UniversalRendererData;
                Assert.That(renderer, Is.Not.Null, path);
                Assert.That(renderer.renderingMode, Is.EqualTo(RenderingMode.ForwardPlus), path);
            }
            Assert.That(PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64), Does.Contain(GraphicsDeviceType.Vulkan));
        }

        [TestCase("Assets/World/Settings/RenderPipeline.asset")]
        [TestCase("Assets/Settings/Rendering/PC_RPAsset.asset")]
        public void DesktopPipelinesOwnBothTemporalUpscalerSettings(string path)
        {
            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(path);
            // The registry can omit unsupported devices on a build machine.
            // Check the serialized data independently of this GPU.
            void Check<T>(string id) where T : UpscalerOptions
            {
                var options = pipeline.upscalerOptions.SingleOrDefault(o => o && o.upscalerId == id);
                Assert.That(options, Is.TypeOf<T>(), id);
                Assert.That(AssetDatabase.GetAssetPath(options), Is.EqualTo(path), id);
            }
            Check<FSR3Options>(FSR3IUpscaler.registeredId);
            Check<DLSSOptions>(DLSSIUpscaler.registeredId);
        }

        [TestCase("Assets/World/Settings/Renderer.asset")]
        [TestCase("Assets/Settings/Rendering/PC_Renderer.asset")]
        [TestCase("Assets/Settings/Rendering/Mobile_Renderer.asset")]
        public void GameplayRenderersKeepDecalsAndAnOverlayWithoutColorCopy(string path)
        {
            var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
            var world = renderer.rendererFeatures.OfType<WorldRenderFeature>().Single();
            Assert.True(world.isActive);
            var outlines = renderer.rendererFeatures.OfType<RenderObjects>()
                .Where(feature => feature.isActive && feature.settings.filterSettings.PassNames.Contains("FFCharacterOutline"));
            Assert.That(world.characterOutlines, Is.EquivalentTo(outlines));
            Assert.That(world.characterOutlines.Select(feature => feature.settings.filterSettings.RenderQueueType),
                Is.EquivalentTo(new[] { RenderQueueType.Opaque, RenderQueueType.Transparent }));
            Assert.True(renderer.rendererFeatures.OfType<DecalRendererFeature>().Single().isActive);
            var overlay = renderer.rendererFeatures.OfType<DamageOverlayFeature>().Single();
            Assert.True(overlay.isActive);
            Assert.False(overlay.fetchColorBuffer);
            Assert.That(overlay.requirements, Is.EqualTo(ScriptableRenderPassInput.None));
            Assert.True(overlay.passMaterial);
            Assert.False(ShaderUtil.ShaderHasError(overlay.passMaterial.shader));
        }

        [Test]
        public void EruptionProjectsOriginalTextureThroughTheServerTarget()
        {
            var root = new GameObject("Attack");
            try
            {
                var target = new Vector3(19, -6, 42);
                var projector = NetworkWorldController.ProjectEruption(root.transform, target, 12);
                Assert.That(projector.transform.position, Is.EqualTo(target));
                Assert.That(Vector3.Dot(projector.transform.forward, Vector3.down), Is.GreaterThan(.999f));
                Assert.That(projector.size, Is.EqualTo(new Vector3(12, 12, 14)));
                Assert.That(projector.pivot.z, Is.EqualTo(1));
                Assert.True(projector.IsValid());
                Assert.False(ShaderUtil.ShaderHasError(projector.material.shader));
                Assert.That(projector.material.FindPass("DecalScreenSpaceProjector"), Is.GreaterThanOrEqualTo(0));
                Assert.That(projector.material.mainTexture.name, Is.EqualTo("eruption-mark"));
                Assert.That(root.GetComponentsInChildren<MeshFilter>(), Is.Empty);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void DamageOnlyTintsGameplayEdgesAndEruptionAppearsOnUnlitGround()
        {
            const int size = 128;
            bool asynchronous = ShaderUtil.allowAsyncCompilation;
            ShaderUtil.allowAsyncCompilation = false;
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(size, size, TextureFormat.RGBA32, false);
            var root = new GameObject("Impact fixture");
            var camera = root.AddComponent<Camera>();
            var pulse = PlayerDamagePulse.Attach(camera);
            var volume = camera.GetComponent<Volume>();
            var profile = volume.profile;
            var material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            try
            {
                var center = new Vector3(700, 500, -200);
                camera.enabled = false;
                camera.tag = "MainCamera";
                camera.transform.SetPositionAndRotation(center + Vector3.up * 12, Quaternion.Euler(90, 0, 0));
                camera.orthographic = true;
                camera.orthographicSize = 6;
                camera.farClipPlane = 25;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.targetTexture = target;

                const string folder = "Logs/GameplayRendering";
                Directory.CreateDirectory(folder);
                void Draw(string capture = null)
                {
                    camera.Render();
                    RenderTexture.active = target;
                    pixels.ReadPixels(new Rect(0, 0, size, size), 0, 0);
                    if (capture != null) File.WriteAllBytes(Path.Combine(folder, capture + ".png"), pixels.EncodeToPNG());
                }

                Draw();
                var darkEdge = pixels.GetPixel(2, 64);
                pulse.Play(AvatarDamage.Critical);
                Draw("critical");
                var critical = pixels.GetPixel(2, 64);
                Assert.That(critical.r, Is.GreaterThan(darkEdge.r + .1f));
                Assert.That(pixels.GetPixel(64, 64).r, Is.LessThan(.05f));
                pulse.Play(AvatarDamage.Infection);
                Draw("infection");
                Assert.That(pixels.GetPixel(2, 64).g, Is.GreaterThan(critical.g + .1f));
                camera.tag = "Untagged";
                Draw();
                Assert.That(pixels.GetPixel(2, 64).g, Is.EqualTo(darkEdge.g).Within(.02f));

                var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
                floor.transform.SetParent(root.transform, false);
                floor.transform.position = center - Vector3.up * .5f;
                floor.transform.rotation = Quaternion.identity;
                floor.transform.localScale = new Vector3(15, 1, 15);
                material.SetColor("_BaseColor", Color.black);
                floor.GetComponent<MeshRenderer>().sharedMaterial = material;
                NetworkWorldController.ProjectEruption(root.transform, center, 8);
                Draw("eruption");
                Assert.That(pixels.GetPixels32().Count(c => c.g > 100 && c.g > c.r + 40), Is.GreaterThan(100));
            }
            finally
            {
                camera.targetTexture = null;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(pixels);
                Object.DestroyImmediate(material);
                Object.DestroyImmediate(root);
                ShaderUtil.allowAsyncCompilation = asynchronous;
            }
            Assert.False(profile);
        }
    }
}

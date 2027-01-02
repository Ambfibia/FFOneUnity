using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Integration;
using FFOne.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class PresentationTests
    {
        [TestCase("Assets/World/Settings/Renderer.asset")]
        [TestCase("Assets/Settings/Rendering/PC_Renderer.asset")]
        [TestCase("Assets/Settings/Rendering/Mobile_Renderer.asset")]
        public void WorldAmbientOcclusionWorksWithUnlitMaterials(string path)
        {
            var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(path);
            Assert.True(renderer.rendererFeatures.OfType<ScreenSpaceAmbientOcclusion>().Any(feature => feature.isActive));
            var profile = AssetDatabase.LoadAssetAtPath<UnityEngine.Rendering.VolumeProfile>(
                "Assets/Settings/Rendering/DefaultVolumeProfile.asset");
            Assert.True(profile.TryGet<ScreenSpaceAmbientOcclusionVolumeOverride>(out var occlusion));
            Assert.True(occlusion.active && occlusion.IsActive());
            Assert.True(occlusion.afterOpaque);
            Assert.AreEqual(ScreenSpaceAmbientOcclusionDepthSource.Depth, occlusion.depthSource);
        }

        [TestCase("ui/en/launcher/login/login_screen_button_bg", 8, 8, 8, 18)]
        [TestCase("ui/en/server-selection/ff-button-normal", 5, 5, 5, 5)]
        [TestCase("ui/en/launcher/login/ff-textfield-normal", 2, 2, 2, 2)]
        [TestCase("ui/en/character/creation/layout/CCLeftIn12BG", 5, 40, 40, 5)]
        [TestCase("ui/en/character/creation/name/CCNameTab1", 5, 10, 5, 21)]
        [TestCase("ui/en/character/creation/name/CCNameTabButtonNormal", 35, 0, 35, 20)]
        [TestCase("ui/en/character/creation/body/checkbox/CCCheckboxChecked", 0, 0, 0, 0)]
        public void ImportedSpritesAndStylesUseTheSameSourceBorders(string path, int left, int bottom, int right, int top)
        {
            var sprite = FFOne.Content.ContentAssets.Load<Sprite>(path);
            Assert.That(sprite, Is.Not.Null, path);
            Assert.That(sprite.border, Is.EqualTo(new Vector4(left, bottom, right, top)));
            var element = new VisualElement(); FFStyle.Background(element, path);
            Assert.That(element.style.backgroundImage.value.sprite, Is.EqualTo(sprite));
            Assert.That(element.style.unitySliceLeft.value, Is.EqualTo(left));
            Assert.That(element.style.unitySliceBottom.value, Is.EqualTo(bottom));
            Assert.That(element.style.unitySliceTop.value, Is.EqualTo(top));
            Assert.That(element.style.unitySliceScale.value, Is.EqualTo(1));
        }
        [Test]
        public void ExplicitCreationBorderDoesNotOverrideTheSharedLoginSprite()
        {
            const string path = "ui/en/launcher/login/ff-textfield-normal";
            var element = new VisualElement();
            FFStyle.Background(element, path, new Vector4(4, 4, 4, 4));
            Assert.That(element.style.backgroundImage.value.sprite, Is.Null);
            Assert.That(element.style.backgroundImage.value.texture, Is.EqualTo(FFOne.Content.ContentAssets.Load<Texture2D>(path)));
            Assert.That(element.style.unitySliceLeft.value, Is.EqualTo(4));
            Assert.That(FFOne.Content.ContentAssets.Load<Sprite>(path).border, Is.EqualTo(new Vector4(2, 2, 2, 2)));
        }
        [Test]
        public void ReskinningButtonDoesNotLeaveOldHoverCallbacksOrBorders()
        {
            var window = ScriptableObject.CreateInstance<EditorWindow>();
            window.Show();
            try
            {
            var button = new Button();
            window.rootVisualElement.Add(button);
            FFStyle.Button(button, "ui/en/launcher/login/ff-textfield-normal", "ui/en/server-selection/ff-button-normal");
            var enter = PointerEnterEvent.GetPooled(); enter.target = button; button.SendEvent(enter); enter.Dispose();
            Assert.That(button.style.unitySliceLeft.value, Is.EqualTo(5));
            FFStyle.Button(button, "ui/en/character/creation/body/checkbox/CCCheckboxChecked");
            var leave = PointerLeaveEvent.GetPooled(); leave.target = button; button.SendEvent(leave); leave.Dispose();
            Assert.That(button.style.unitySliceLeft.value, Is.Zero);
            Assert.That(button.style.backgroundImage.value.sprite.name, Is.EqualTo("CCCheckboxChecked"));
            }
            finally { window.Close(); }
        }
        [Test]
        public void DisplayCaptionsAreUppercaseAndAcceptedFontsContainLatinAndCyrillic()
        {
            Assert.That(FFStyle.Caption("Log in / Запомнить"), Is.EqualTo("LOG IN / ЗАПОМНИТЬ"));
            foreach (var name in new[] { "jeffe", "chaletbook-regular" })
            {
                var source = FFOne.Content.ContentAssets.Load<Font>("fonts/" + name);
                var sdf = FFOne.Content.ContentAssets.Load<FontAsset>("fonts/" + name + "-sdf");
                Assert.That(sdf, Is.Not.Null);
                Assert.That(sdf.sourceFontFile, Is.EqualTo(source));
                Assert.That(sdf.TryAddCharacters("USERNAME ПАРОЛЬ Ёё"), Is.True);
            }
        }
        [Test]
        public void PreviewResolutionSupersamplesPhysicalPixelsAndPreservesAspect()
        {
            Assert.That(PreviewStage.PreviewResolution(new Vector2(812.1f, 861.7f)), Is.EqualTo(new Vector2Int(1625, 1724)));
            Assert.That(PreviewStage.PreviewResolution(new Vector2(550, 583)), Is.EqualTo(new Vector2Int(1100, 1166)));
            Assert.That(PreviewStage.PreviewResolution(new Vector2(8192, 4096)), Is.EqualTo(new Vector2Int(4096, 2048)));
            Assert.That(PreviewRenderQuality.Resolution(new Vector2(64, 80), 1.5f), Is.EqualTo(new Vector2Int(192, 240)), "Panel density must be included once in addition to element transforms.");
            Assert.That(PreviewRenderQuality.Resolution(new Vector2(float.NaN, 80)), Is.EqualTo(Vector2Int.one));
        }
        [TestCase(CameraLayers.Avatar)]
        [TestCase(CameraLayers.Nano)]
        public void PreviewRendersMultisampledColorAndDepthBeforeResolvingForUi(int layer)
        {
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null) Assert.Ignore("Requires a graphics device.");
            var owner = new GameObject("Preview MSAA test");
            var camera = owner.AddComponent<Camera>();
            camera.enabled = false;
            camera.cullingMask = 1 << layer;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.clear;
            PreviewRenderQuality.Configure(camera);
            // An opaque, tilted edge must cover a fraction of the samples in some pixels.
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            quad.layer = layer;
            quad.transform.SetParent(owner.transform, false);
            quad.transform.localPosition = Vector3.forward * 2;
            quad.transform.localRotation = Quaternion.Euler(0, 0, 23);
            var material = new Material(Shader.Find("Universal Render Pipeline/Unlit"));
            quad.GetComponent<Renderer>().sharedMaterial = material;
            var target = PreviewRenderQuality.Create(new Vector2Int(128, 128), owner.name);
            Texture2D image = null;
            var previous = RenderTexture.active;
            var probe = new PreviewSamplesPass();
            RenderPipelineManager.beginCameraRendering += probe.Enqueue;
            try
            {
                Assert.True(target.Create());
                camera.targetTexture = target;
                if (layer == CameraLayers.Nano)
                    RenderPipeline.SubmitRenderRequest(camera, new UniversalRenderPipeline.SingleCameraRequest { destination = target });
                else
                    camera.Render();

                var descriptor = target.descriptor;
                descriptor.msaaSamples = 4;
                int expected = SystemInfo.GetRenderTextureSupportedMSAASampleCount(descriptor);
                var samples = probe.Read(target);
                image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
                RenderTexture.active = target;
                image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
                int edges = image.GetPixels32().Count(pixel => pixel.a > 0 && pixel.a < 255);
                TestContext.WriteLine($"MSAA color={samples.Color}, depth={samples.Depth}, UI={target.antiAliasing}, supported={expected}, partial pixels={edges}");
                Assert.True(camera.allowMSAA);
                Assert.AreEqual(CameraType.Preview, camera.cameraType);
                Assert.That(samples.Color, Is.EqualTo(expected));
                Assert.That(samples.Depth, Is.EqualTo(expected));
                Assert.That(target.antiAliasing, Is.EqualTo(1));
                if (expected > 1) Assert.That(edges, Is.Positive);
            }
            finally
            {
                RenderPipelineManager.beginCameraRendering -= probe.Enqueue;
                RenderTexture.active = previous;
                camera.targetTexture = null;
                target.Release();
                UnityEngine.Object.DestroyImmediate(image);
                UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(target);
                UnityEngine.Object.DestroyImmediate(owner);
            }
        }

        [Test]
        public void PreviewKeepsItsRenderedTextureThroughPixelJitterAndUnsettledLayout()
        {
            object view = PreviewView();
            var type = view.GetType();
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var resize = typeof(PreviewStage).GetMethod("ResizeTexture", flags);
            var present = typeof(PreviewStage).GetMethod("PublishRenderedFrame", flags);
            var request = typeof(PreviewStage).GetMethod("RequestFrame", flags);
            try
            {
                resize.Invoke(null, new object[] { view, new Vector2Int(550, 583) });
                var texture = (RenderTexture)type.GetField("Texture").GetValue(view);
                var image = (Image)type.GetField("Target").GetValue(view);
                var camera = (Camera)type.GetField("Camera").GetValue(view);
                Assert.That(image.image, Is.Null, "Unrendered textures must not replace the first frame.");
                present.Invoke(null, new[] { view });
                request.Invoke(null, new object[] { view, 2 });
                foreach (var size in new[] { new Vector2Int(551, 584), new Vector2Int(550, 583), new Vector2Int(650, 683), new Vector2Int(660, 693) })
                {
                    resize.Invoke(null, new object[] { view, size });
                    Assert.That(type.GetField("Texture").GetValue(view), Is.SameAs(texture));
                    Assert.That(image.image, Is.SameAs(texture));
                    Assert.That(camera.targetTexture, Is.SameAs(texture));
                    Assert.That(texture.IsCreated(), Is.True);
                }
                type.GetField("FrameDelay").SetValue(view, 2);
                resize.Invoke(null, new object[] { view, new Vector2Int(660, 693) });
                resize.Invoke(null, new object[] { view, new Vector2Int(660, 693) });
                var resized = (RenderTexture)type.GetField("Texture").GetValue(view);
                Assert.That(resized.width, Is.EqualTo(660));
                Assert.That(resized.height, Is.EqualTo(693));
                Assert.That(image.image, Is.SameAs(texture), "Retain the previous frame until the new size is rendered.");
                Assert.That(texture.IsCreated(), Is.True);
                present.Invoke(null, new[] { view });
                Assert.That(image.image, Is.SameAs(resized));
                Assert.That(camera.targetTexture, Is.SameAs(resized));
                Assert.That(type.GetField("FrameDelay").GetValue(view), Is.EqualTo(2));
            }
            finally { ((IDisposable)view).Dispose(); }
        }
        [Test]
        public void PausingPreviewReleasesDisplayedAndPendingFramesAndSupportsAnotherResize()
        {
            object view = PreviewView();
            var type = view.GetType();
            var camera = (Camera)type.GetField("Camera").GetValue(view);
            var image = (Image)type.GetField("Target").GetValue(view);
            const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic;
            var resize = typeof(PreviewStage).GetMethod("ResizeTexture", flags);
            var present = typeof(PreviewStage).GetMethod("PublishRenderedFrame", flags);
            void Resize(int size)
            {
                for (int i = 0; i < 3; i++)
                    resize.Invoke(null, new object[] { view, new Vector2Int(size, size) });
            }
            try
            {
                Resize(24);
                present.Invoke(null, new[] { view });
                var displayed = camera.targetTexture;
                Resize(40);
                var intermediate = camera.targetTexture;
                Resize(56);
                var pending = camera.targetTexture;
                Assert.IsFalse(intermediate);
                Assert.IsTrue(displayed && pending);
                Assert.AreSame(displayed, image.image);

                type.GetMethod("Pause").Invoke(view, null);
                Assert.IsFalse(displayed || pending);
                Assert.IsNull(image.image);
                Assert.IsNull(camera.targetTexture);
                camera.transform.parent.gameObject.SetActive(true);
                Resize(24);
                present.Invoke(null, new[] { view });
                Assert.IsTrue(camera.targetTexture.IsCreated());
                Assert.AreSame(camera.targetTexture, image.image);
            }
            finally { ((IDisposable)view).Dispose(); }
        }

        [Test]
        public void FramingAnAvatarDoesNotEnableItsHiddenCamera()
        {
            var owner = new GameObject("Preview stage test");
            owner.SetActive(false);
            var stage = owner.AddComponent<PreviewStage>();
            object view = PreviewView();
            typeof(PreviewStage).GetField("main", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(stage, view);
            var camera = (Camera)view.GetType().GetField("Camera").GetValue(view);
            try
            {
                camera.enabled = false;
                typeof(PreviewStage).GetMethod("Frame", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(stage, new[] { view });
                Assert.That(view.GetType().GetField("HasFrame").GetValue(view), Is.True);
                Assert.That(camera.enabled, Is.False);
            }
            finally { ((IDisposable)view).Dispose(); UnityEngine.Object.DestroyImmediate(owner); }
        }
        static object PreviewView()
        {
            var type = typeof(PreviewStage).GetNestedType("View", BindingFlags.NonPublic);
            object view = Activator.CreateInstance(type, true);
            var root = new GameObject("Preview resource test");
            var avatar = GameObject.CreatePrimitive(PrimitiveType.Cube);
            avatar.transform.SetParent(root.transform, false);
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.transform.SetParent(root.transform, false);
            camera.enabled = false;
            type.GetField("Root").SetValue(view, root);
            type.GetField("Avatar").SetValue(view, avatar.AddComponent<NativeAvatarPreview>());
            type.GetField("Camera").SetValue(view, camera);
            type.GetField("Target").SetValue(view, new Image());
            return view;
        }
        [Test]
        public void MainSceneAndUrpIncludeTheCharacterInkPass()
        {
            Assert.That(EditorBuildSettings.scenes.Single(s => s.enabled).path, Is.EqualTo("Assets/Scenes/Bootstrap/Main.unity"));
            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(ContentPaths.Resolve("Assets/Settings/PC_RPAsset.asset"));
            Assert.That(pipeline.msaaSampleCount, Is.EqualTo(4));
            var renderer = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(ContentPaths.Resolve("Assets/Settings/PC_Renderer.asset"));
            var ink = renderer.rendererFeatures.OfType<RenderObjects>().Where(f => f.settings.filterSettings.PassNames.Contains("FFCharacterOutline")).ToArray();
            Assert.That(ink.Length, Is.EqualTo(2));
            Assert.That(ink.Select(f => f.settings.filterSettings.RenderQueueType), Is.EquivalentTo(new[] { RenderQueueType.Opaque, RenderQueueType.Transparent }));
            Assert.That(Shader.Find("FFOne/NativeToon").isSupported, Is.True);
        }
    }
}

using System.Linq;
using System.Reflection;
using FFOne.Content;
using FFOne.Tutorial;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class WeaponRendererTests
    {
        [TestCase(321, true)]
        [TestCase(808, true)]
        [TestCase(788, true)]
        [TestCase(789, true)]
        [TestCase(837, true)]
        [TestCase(840, true)]
        [TestCase(747, false)]
        [TestCase(797, false)]
        [TestCase(798, false)]
        public void WeaponFlightUsesOneNativeStripWithItsPublishedTexture(int id, bool laser)
        {
            var definition = EffectPrefabs.Load(EffectPrefabs.Resource(id, true));
            Assert.True(PrefabUtility.IsPartOfPrefabAsset(definition.WeaponTrail));
            var material = definition.WeaponTrail.sharedMaterial;
            Assert.That(material.mainTexture, Is.SameAs(definition.WorldTrailMaterial.mainTexture));
            Assert.False(material.IsKeywordEnabled(NativeWoundTrail.Keyword));

            var parent = new GameObject("Weapon fixture");
            try
            {
                var muzzle = new Vector3(3, 5, 9);
                var shot = NativeCombatEffect.Spawn(parent.transform, id, 2, true, null, -1, muzzle);
                Assert.That(shot.GetComponent<TutorialEffectPlayback>().Trail, Is.Null);
                var strip = shot.GetComponentsInChildren<Renderer>()
                    .Single(renderer => renderer is LineRenderer or TrailRenderer);
                Assert.That(strip.sharedMaterial, Is.SameAs(material));
                if (laser)
                {
                    var beam = (LineRenderer)strip;
                    Assert.True(beam.useWorldSpace);
                    Assert.That(beam.positionCount, Is.EqualTo(2));
                    Assert.That(beam.widthMultiplier, Is.EqualTo(2 * definition.TrailHeight).Within(.0001f));
                    shot.transform.position += new Vector3(5, 1, 2);
                    typeof(TutorialEffectPlayback).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(shot.GetComponent<TutorialEffectPlayback>(), null);
                    Assert.That(beam.GetPosition(0), Is.EqualTo(shot.transform.position));
                    Assert.That(beam.GetPosition(1), Is.EqualTo(muzzle));
                }
                else
                {
                    var trail = (TrailRenderer)strip;
                    Assert.True(trail.emitting);
                    Assert.That(trail.widthMultiplier, Is.EqualTo(2 * definition.TrailHeight).Within(.0001f));
                    Assert.That(trail.time, Is.Positive);
                    Assert.That(trail.GetPosition(0), Is.EqualTo(muzzle));
                }
            }
            finally { Object.DestroyImmediate(parent); }
        }

        [TestCase(405, 782)]
        [TestCase(667, 779)]
        [TestCase(752, 780)]
        [TestCase(753, 784)]
        [TestCase(756, 783)]
        [TestCase(504, 776)]
        [TestCase(503, 777)]
        [TestCase(781, 0)]
        [TestCase(767, 0)]
        public void EachExplosionHasOneBoundedLight(int normal, int charged)
        {
            var system = FlashEmitter(normal);
            if (charged > 0)
            {
                var shared = PrefabUtility.GetCorrespondingObjectFromSource(system);
                Assert.True(shared);
                Assert.That(PrefabUtility.GetCorrespondingObjectFromSource(FlashEmitter(charged)), Is.SameAs(shared));
            }
            // ES767 scatters the tutorial flyover explosions across the scene.
            if (normal != 767) Assert.False(system.shape.enabled);
            var lights = system.lights;
            Assert.True(PrefabUtility.IsPartOfPrefabAsset(lights.light));
            Assert.That(lights.light.type, Is.EqualTo(LightType.Point));
            Assert.That(lights.light.shadows, Is.EqualTo(LightShadows.None));
            Assert.That(lights.maxLights, Is.EqualTo(1));
            Assert.That(lights.ratio, Is.EqualTo(1));
            Assert.That(lights.intensity.Evaluate(0), Is.Positive);
            Assert.That(lights.intensity.Evaluate(.2f / system.main.startLifetime.constant), Is.EqualTo(0f).Within(.0001f));
        }

        static ParticleSystem FlashEmitter(int id) =>
            EffectPrefabs.Load(EffectPrefabs.Resource(id))
                .Emitters.Select(binding => binding.System).Single(prefab => prefab.lights.enabled);

        [Test]
        public void ExplosionIlluminatesToonSurfaceAndRestoresBaseColour()
        {
            bool asyncCompilation = ShaderUtil.allowAsyncCompilation;
            var root = new GameObject("Impact light camera");
            var target = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGB32);
            var result = new Texture2D(1, 1, TextureFormat.RGB24, false);
            var surface = new Material(Shader.Find("FFOne/NativeToon"));
            var transparent = new Material(Shader.Find("FFOne/WorldParticle"));
            var previous = RenderTexture.active;
            try
            {
                ShaderUtil.allowAsyncCompilation = false;
                var camera = root.AddComponent<Camera>();
                camera.enabled = false;
                camera.orthographic = true;
                camera.orthographicSize = 1;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.allowHDR = camera.allowMSAA = false;
                camera.cullingMask = 1 << 31;
                camera.targetTexture = target;
                var quad = new GameObject("Toon surface");
                quad.transform.SetParent(root.transform, false);
                quad.transform.localPosition = Vector3.forward * 4;
                quad.layer = 31;
                surface.SetVector("_Color", new Vector4(.25f, .25f, .25f, 1));
                surface.SetFloat("_Cull", 0);
                surface.SetFloat("_Outline", 0);
                quad.AddComponent<MeshFilter>().sharedMesh = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
                quad.AddComponent<MeshRenderer>().sharedMaterial = surface;
                // Particle lights are culled with their emitter. Keep it visible to
                // the camera but transparent, so the measured change is lighting.
                var system = Object.Instantiate(FlashEmitter(405), root.transform);
                system.transform.localPosition = Vector3.forward * 3.3f;
                system.gameObject.layer = 31;
                transparent.SetColor("_TintColor", Color.clear);
                system.GetComponent<ParticleSystemRenderer>().sharedMaterial = transparent;
                byte Red()
                {
                    var request = new UniversalRenderPipeline.SingleCameraRequest { destination = target };
                    if (RenderPipeline.SupportsRenderRequest(camera, request)) RenderPipeline.SubmitRenderRequest(camera, request);
                    else camera.Render();
                    RenderTexture.active = target;
                    result.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
                    result.Apply();
                    return result.GetPixels32()[0].r;
                }
                byte baseline = Red();
                Assert.That(baseline, Is.Positive);
                system.Simulate(.015f, false, true, false);
                Assert.That(Red(), Is.GreaterThan(baseline + 5));
                system.Simulate(.24f, false, false, false);
                Assert.That(Red(), Is.EqualTo(baseline).Within(1));
                Assert.False(ShaderUtil.ShaderHasError(surface.shader));
            }
            finally
            {
                ShaderUtil.allowAsyncCompilation = asyncCompilation;
                RenderTexture.active = previous;
                Object.DestroyImmediate(root);
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(result);
                Object.DestroyImmediate(surface);
                Object.DestroyImmediate(transparent);
            }
        }
    }
}

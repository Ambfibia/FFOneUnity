using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering.Universal;

namespace FFOne.Tests
{
    public sealed class WaterImmersionTests
    {
        static readonly Vector3 Origin = new Vector3(10000, 50, 10000);
        GameObject owner;
        PhysicsScene physics;

        [SetUp]
        public void SetUp()
        {
            owner = new GameObject("Immersion test");
            owner.transform.position = Origin;
            physics = owner.scene.GetPhysicsScene();
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(owner);
        }

        [TestCase(SurfaceInfection.WaterLayer, false)]
        [TestCase(SurfaceInfection.FusionMatterLayer, true)]
        public void CameraCrossesOnlyOccupiedWaterCells(int layer, bool infected)
        {
            var surface = FFOne.Editor.WaterShapeEditor.Create(WaterShape.Kind.Brush, owner);
            surface.gameObject.layer = layer;
            surface.Cells = new[] { Vector2Int.zero, Vector2Int.right };
            surface.CellSize = 1;
            surface.Rebuild();
            Physics.SyncTransforms();
            var center = surface.transform.TransformPoint(new Vector3(.5f, 0, .5f));
            var sample = Immersion.Sample(physics, center + Vector3.down);
            Assert.That(sample.Depth, Is.EqualTo(1).Within(.0001f));
            Assert.That(sample.Infected, Is.EqualTo(infected));
            Assert.That(sample.Strength, Is.EqualTo(1));
            Assert.That(sample.Fog(Vector4.zero).w, Is.GreaterThan(0));
            Assert.That(Immersion.Sample(physics, center - Vector3.up * .125f).Strength, Is.EqualTo(.5f).Within(.001f));
            Assert.That(Immersion.Sample(physics, center + Vector3.up).Strength, Is.Zero);
            var crossing = Immersion.Sample(physics, center + Vector3.up * .03f, .1f);
            Assert.That(crossing.HasSurface, Is.True);
            Assert.That(crossing.Depth, Is.EqualTo(-.03f).Within(.0001f));
            Assert.That(crossing.Normal.y, Is.GreaterThan(.99f));
            Assert.That(crossing.Strength, Is.Zero);
            Assert.That(Immersion.Sample(physics, center + Vector3.forward + Vector3.down).Strength, Is.Zero);
            Assert.That(Immersion.Sample(physics, center - Vector3.up * 50).Strength, Is.Zero);
            surface.enabled = false;
            Assert.That(Immersion.Sample(physics, center - Vector3.up).Strength, Is.Zero);
        }

        [Test]
        public void OrbitCrossesLiquidAndStillStopsAtSolidGround()
        {
            var cameraObject = new GameObject("Camera");
            cameraObject.transform.SetParent(owner.transform, false);
            var camera = cameraObject.AddComponent<Camera>();
            var surface = FFOne.Editor.WaterShapeEditor.Create(WaterShape.Kind.Surface, owner);
            var ground = new GameObject("Ground");
            ground.transform.SetParent(owner.transform, false);
            ground.transform.localPosition = Vector3.down * 4;
            ground.AddComponent<BoxCollider>().size = new Vector3(10, 1, 10);
            var focus = Origin + Vector3.up * 2;
            foreach (var layer in new[] { 0, SurfaceInfection.WaterLayer, SurfaceInfection.FusionMatterLayer })
            {
                surface.gameObject.layer = layer;
                Physics.SyncTransforms();
                var offset = NativePlayerCamera.ResolveOffset(camera, camera.transform, focus, Vector3.down * 8);
                if (layer == 0) Assert.That(offset.magnitude, Is.InRange(1f, 2f));
                else Assert.That(offset.magnitude, Is.InRange(4f, 5.5f));
            }
        }

        [Test]
        public void DeepVolumeSupportsDryAirPocketsAndDisabling()
        {
            var sea = owner.AddComponent<WaterVolume>();
            sea.Depth = 180;
            sea.Liquid = WaterVolume.Medium.FusionMatter;
            var point = Origin + Vector3.down * 120;
            var air = new GameObject("Dry pocket");
            air.transform.SetParent(owner.transform);
            air.transform.position = point + Vector3.up;
            var pocket = air.AddComponent<WaterVolume>();
            pocket.Liquid = WaterVolume.Medium.Air;
            LifecycleTest.Invoke(sea, "OnEnable");
            try
            {
                Assert.That(Immersion.Sample(physics, point).Infected, Is.True);
                Assert.That(Immersion.Sample(physics, point).Depth, Is.EqualTo(120));
                Assert.That(Immersion.Sample(physics, point + Vector3.right * 20).Depth, Is.Zero);
                Assert.That(Immersion.Sample(physics, Origin + Vector3.down * 190).Depth, Is.Zero);
                LifecycleTest.Invoke(pocket, "OnEnable");
                Assert.That(Immersion.Sample(physics, point).Strength, Is.Zero);
                LifecycleTest.Invoke(pocket, "OnDisable");
                Assert.That(Immersion.Sample(physics, point).Strength, Is.EqualTo(1));
            }
            finally
            {
                LifecycleTest.Invoke(pocket, "OnDisable");
                LifecycleTest.Invoke(sea, "OnDisable");
            }
            Assert.That(Immersion.Sample(physics, point).Strength, Is.Zero);
        }

        [Test]
        public void ShoreFoamRequestsDepthOnlyWhileTheWorldCameraIsActive()
        {
            var camera = owner.AddComponent<Camera>();
            var data = camera.GetUniversalAdditionalCameraData();
            data.requiresDepthOption = CameraOverrideOption.Off;
            var projection = owner.AddComponent<WorldCameraProjection>();
            LifecycleTest.Invoke(projection, "Awake");
            LifecycleTest.Invoke(projection, "OnEnable");
            try
            {
                Assert.That(data.requiresDepthTexture, Is.True);
            }
            finally
            {
                LifecycleTest.Invoke(projection, "OnDisable");
            }
            Assert.That(data.requiresDepthOption, Is.EqualTo(CameraOverrideOption.Off));
        }

        [Test]
        public void UnderwaterShaderIsPackaged()
        {
            var shader = Resources.Load<Shader>("WorldUnderwater");
            Assert.IsTrue(shader);
            Assert.IsFalse(ShaderUtil.ShaderHasError(shader));
        }
    }
}

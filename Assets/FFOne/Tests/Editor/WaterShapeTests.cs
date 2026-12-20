using FFOne.World;
using NUnit.Framework;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WaterShapeTests
    {
        GameObject go;
        WaterShape water;
        Mesh Mesh => go.GetComponent<MeshFilter>().sharedMesh;

        [SetUp]
        public void SetUp()
        {
            go = new GameObject("Test water");
            water = go.AddComponent<WaterShape>();
        }

        [TearDown]
        public void CleanUp() => Object.DestroyImmediate(go);

        [Test]
        public void SurfaceHasUpwardNormalsAndReusesMesh()
        {
            var mesh = Mesh;
            water.Width = 32;
            water.Length = 12;
            water.Rebuild();
            Assert.That(Mesh, Is.SameAs(mesh));
            Assert.That(mesh.vertexCount, Is.EqualTo(4));
            Assert.That(mesh.bounds.size, Is.EqualTo(new Vector3(32, 0, 12)));
            foreach (var normal in mesh.normals)
                Assert.That(normal, Is.EqualTo(Vector3.up));
            water.enabled = false;
            Assert.That(Mesh, Is.Null);
            water.enabled = true;
            Assert.That(Mesh.vertexCount, Is.EqualTo(4));
        }

        [Test]
        public void VerticalWaterfallPreservesWidthAndDistance()
        {
            water.Shape = WaterShape.Kind.Waterfall;
            water.Points = new[] { Vector3.zero, Vector3.down * 12 };
            water.RepeatLength = 3;
            water.Rebuild();
            var vertices = Mesh.vertices;
            for (int i = 0; i < vertices.Length; i += 2)
                Assert.That(Vector3.Distance(vertices[i], vertices[i+1]), Is.EqualTo(water.Width).Within(.0001f));
            Assert.That(Mesh.uv[^1].y, Is.EqualTo(4).Within(.0001f));
            Assert.That(Mesh.uv2[^1].y, Is.EqualTo(1));
        }

        [TestCase(WaterShape.Kind.Surface)]
        [TestCase(WaterShape.Kind.River)]
        [TestCase(WaterShape.Kind.Waterfall)]
        [TestCase(WaterShape.Kind.Splash)]
        [TestCase(WaterShape.Kind.Foam)]
        public void MenuCreatesVisibleSurface(WaterShape.Kind kind)
        {
            var item = FFOne.Editor.WaterShapeEditor.Create(kind, go);
            Assert.That(item.transform.parent, Is.EqualTo(go.transform));
            Assert.That(item.GetComponent<MeshFilter>().sharedMesh.vertexCount, Is.GreaterThanOrEqualTo(4));
            var material = item.GetComponent<MeshRenderer>().sharedMaterial;
            Assert.That(material.shader.name, Is.EqualTo(kind == WaterShape.Kind.Surface || kind == WaterShape.Kind.River
                ? "FFOne/NativeWater" : "FFOne/WaterFlow"));
            Assert.That(UnityEditor.ShaderUtil.ShaderHasError(material.shader), Is.False);
        }

        [Test]
        public void SplashDistributesSprayAcrossTheFootAndCanDisableIt()
        {
            water.Shape = WaterShape.Kind.Splash;
            water.Width = 12;
            water.SprayHeight = 1;
            water.Rebuild();
            Assert.That(Mesh.vertexCount, Is.GreaterThan(8));
            var vertices = Mesh.vertices;
            Assert.That(vertices[4].x, Is.LessThan(-4));
            Assert.That(vertices[^1].x, Is.GreaterThan(4));
            Assert.That(Mesh.bounds.max.y, Is.GreaterThanOrEqualTo(water.SprayHeight));
            Assert.That(Mesh.uv2[4].y, Is.LessThan(0));
            water.SprayHeight = 0;
            water.Rebuild();
            Assert.That(Mesh.vertexCount, Is.EqualTo(4));
        }

        [Test]
        public void ShortPathClearsPreviousGeometry()
        {
            water.Shape = WaterShape.Kind.River;
            water.Points = new[] { Vector3.zero };
            water.Rebuild();
            Assert.That(Mesh.vertexCount, Is.Zero);
        }
    }
}

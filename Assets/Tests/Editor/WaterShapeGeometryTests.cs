using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace FFOne.Tests
{
    public sealed class WaterShapeGeometryTests
    {
        GameObject go;
        WaterShape area;
        MeshCollider liquid;
        Mesh Mesh => go.GetComponent<MeshFilter>().sharedMesh;

        [SetUp]
        public void SetUp()
        {
            go = new GameObject("Editable water", typeof(MeshFilter), typeof(MeshRenderer));
            area = go.AddComponent<WaterShape>();
            liquid = go.AddComponent<MeshCollider>();
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(go);

        [TestCase(false)]
        [TestCase(true)]
        public void ConcaveBoundaryKeepsTheInletDryRegardlessOfWinding(bool reverse)
        {
            area.Shape = WaterShape.Kind.Polygon;
            area.Points = new[]
            {
                new Vector3(0, 0, 0), new Vector3(2, 0, 0), new Vector3(4, 0, 0),
                new Vector3(4, 2, 1), new Vector3(1, 0, 1), new Vector3(1, 0, 3),
                new Vector3(0, 0, 3), new Vector3(0, 0, 0)
            };
            if (reverse) System.Array.Reverse(area.Points);
            area.Rebuild();
            AssertFootprint(6);
            Assert.That(Hit(.5f, 2), Is.True);
            Assert.That(Hit(2, 2), Is.False);
            area.enabled = false;
            Assert.That(liquid.sharedMesh, Is.Null);
            area.enabled = true;
            AssertFootprint(6);
        }

        [Test]
        public void SelfIntersectionClearsTheOldVisualAndCollisionMesh()
        {
            area.Shape = WaterShape.Kind.Polygon;
            area.Points = new[] { Vector3.zero, new Vector3(3, 0, 3), Vector3.forward, Vector3.right * 2 };
            area.Rebuild();
            Assert.That(area.GeometryError, Is.Not.Empty);
            Assert.That(Mesh.vertexCount, Is.Zero);
            Assert.That(liquid.sharedMesh, Is.Null);
            area.Points = new[] { Vector3.zero, Vector3.forward, Vector3.right };
            area.Rebuild();
            AssertFootprint(.5f);
        }

        [Test]
        public void BrushPreservesHolesIslandsAndRepeatedStrokes()
        {
            area.Shape = WaterShape.Kind.Brush;
            area.CellSize = 2;
            area.Cells = new[]
            {
                new Vector2Int(-1, -1), new Vector2Int(0, -1), new Vector2Int(1, -1),
                new Vector2Int(-1, 0), new Vector2Int(1, 0), new Vector2Int(1, 0),
                new Vector2Int(-1, 1), new Vector2Int(0, 1), new Vector2Int(1, 1),
                new Vector2Int(5, 0)
            };
            area.Rebuild();
            AssertFootprint(36);
            Assert.That(Hit(1, 1), Is.False);
            Assert.That(Hit(-.5f, 1), Is.True);
            Assert.That(Hit(11, .5f), Is.True);
            Assert.That(Hit(9, .5f), Is.False);
            area.Cells = System.Array.Empty<Vector2Int>();
            area.Rebuild();
            Assert.That(Mesh.vertexCount, Is.Zero);
            Assert.That(liquid.sharedMesh, Is.Null);
        }

        [Test]
        public void FillCoalescesCellsIntoOneRectangle()
        {
            area.Shape = WaterShape.Kind.Brush;
            area.Cells = new Vector2Int[64 * 64];
            for (int i = 0; i < area.Cells.Length; i++)
                area.Cells[i] = new Vector2Int(i % 64, i / 64);
            area.Rebuild();
            AssertFootprint(64 * 64);
            Assert.That(Mesh.vertexCount, Is.EqualTo(4));
        }

        [Test]
        public void WideSurfaceSplitsLongCollisionEdgesAndInterpolatesUVs()
        {
            area.Width = area.Length = 512;
            area.Rebuild();
            AssertFootprint(512 * 512);
            var vertices = Mesh.vertices;
            var indices = Mesh.triangles;
            var uv = Mesh.uv;
            for (int i = 0; i < vertices.Length; i++)
            {
                Assert.That(uv[i].x, Is.EqualTo(.5f + vertices[i].x / 512));
                Assert.That(uv[i].y, Is.EqualTo(.5f + vertices[i].z / 512));
            }
            for (int i = 0; i < indices.Length; i++)
            {
                int next = i % 3 == 2 ? i - 2 : i + 1;
                Assert.That(Vector3.Distance(vertices[indices[i]], vertices[indices[next]]), Is.LessThanOrEqualTo(256));
            }
        }

        [Test]
        public void LeftAndRightBanksInterpolateIndependently()
        {
            area.Shape = WaterShape.Kind.River;
            area.Subdivisions = 2;
            area.Banks = new[] { new Vector2(1, 2), new Vector2(5, 4) };
            area.Rebuild();
            AssertFootprint(60);
            Assert.That(Mesh.vertices[2].x, Is.EqualTo(-3));
            Assert.That(Mesh.vertices[3].x, Is.EqualTo(3));
            Assert.That(Mesh.vertices[4], Is.EqualTo(area.Points[1] - area.GetRight(1) * 5));
            Assert.That(Mesh.vertices[5], Is.EqualTo(area.Points[1] + area.GetRight(1) * 4));
        }

        [Test]
        public void RiverFlowTracksPathDistanceThroughABendOnlyWhenEnabled()
        {
            area.Shape = WaterShape.Kind.River;
            area.Points = new[] { Vector3.zero, Vector3.forward * 10, new Vector3(15, 0, 10) };
            area.Subdivisions = 1;
            area.RepeatLength = 8;
            area.FlowSpeed = -2;
            area.Rebuild();
            Assert.That(Mesh.uv3, Is.Empty);
            area.FollowRiver = true;
            area.Rebuild();
            var stream = new System.Collections.Generic.List<Vector4>();
            Mesh.GetUVs(2, stream);
            Assert.That(stream[2], Is.EqualTo(new Vector4(-4, 10, .125f, -2)));
            Assert.That(stream[5], Is.EqualTo(new Vector4(4, 25, .125f, -2)));
            Assert.That(Mesh.uv[^1].y, Is.EqualTo(25f / 8));
            area.FollowRiver = false;
            area.Rebuild();
            Assert.That(Mesh.uv3, Is.Empty);
        }

        [Test]
        public void TwoPointFallFollowsAnArcAndHasNoSupportingCollider()
        {
            area.Shape = WaterShape.Kind.Waterfall;
            area.Points = new[] { Vector3.zero, new Vector3(6, -12, 0) };
            area.Subdivisions = 2;
            area.Rebuild();
            var vertices = Mesh.vertices;
            Assert.That((vertices[2] + vertices[3]) * .5f, Is.EqualTo(new Vector3(3, -3, 0)));
            Assert.That(area.GetRight(0), Is.EqualTo(Vector3.back));
            Assert.That(liquid.sharedMesh, Is.Null);
        }

        [Test]
        public void CollisionRebuildReadsTheLiveSurfaceWithoutReplacingIt()
        {
            area.Rebuild();
            liquid.enabled = false;
            var live = Mesh;
            using (var source = new EnvironmentCellBinding.CollisionSource(liquid, "cell"))
            {
                Assert.That(source.Generated, Is.True);
                Assert.That(source.Mesh, Is.SameAs(live));
                Assert.That(source.Mesh.HasPreBakeCollisionMesh(liquid.convex), Is.True);
            }
            Assert.That(liquid.sharedMesh, Is.SameAs(live));
            Assert.That(Mesh, Is.SameAs(live));
            live.SetPreBakeCollisionMesh(false, false);
            Assert.Throws<System.IO.InvalidDataException>(() => new EnvironmentCellBinding.CollisionSource(liquid, "cell"));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DisabledWaterIsValidatedWithoutActivatingOrPersistingAMesh(bool disableObject)
        {
            area.Shape = WaterShape.Kind.River;
            area.Points = new[] { Vector3.zero, Vector3.forward * 640 };
            area.Subdivisions = 1;
            area.Rebuild();
            string hash = NativeSceneCollisionRebuild.GeometryHash(Mesh);
            if (disableObject) go.SetActive(false);
            else area.enabled = false;
            Mesh preview;
            using (var source = new EnvironmentCellBinding.CollisionSource(liquid, "cell"))
            {
                Assert.That(source.Generated, Is.True);
                preview = source.Mesh;
                Assert.That(NativeSceneCollisionRebuild.GeometryHash(preview), Is.EqualTo(hash));
                Assert.That(preview.HasPreBakeCollisionMesh(liquid.convex), Is.True);
                Assert.That(area.isActiveAndEnabled, Is.False);
                Assert.That(Mesh, Is.Null);
                Assert.That(liquid.sharedMesh, Is.Null);
            }
            Assert.That(preview == null, Is.True);
            area.Points = new[] { Vector3.zero };
            Assert.Throws<System.IO.InvalidDataException>(() => new EnvironmentCellBinding.CollisionSource(liquid, "cell"));
            Assert.That(liquid.sharedMesh, Is.Null);
        }

        [Test]
        public void DisabledAuthoredWaterStillRequiresItsOwnColliderMesh()
        {
            area.enabled = false;
            area.Shape = WaterShape.Kind.Authored;
            Assert.Throws<System.IO.InvalidDataException>(() => new EnvironmentCellBinding.CollisionSource(liquid, "cell"));
        }

        [Test]
        public void AuthoredColliderOnlyDoesNotGainRenderingComponents()
        {
            var contact = new GameObject("Contact", typeof(MeshCollider));
            contact.transform.SetParent(go.transform);
            var collider = contact.GetComponent<MeshCollider>();
            collider.sharedMesh = Mesh;
            var authored = contact.AddComponent<WaterShape>();
            authored.Shape = WaterShape.Kind.Authored;
            authored.SurfaceCollider = collider;
            authored.Rebuild();
            authored.enabled = false;
            authored.enabled = true;
            Assert.That(collider.sharedMesh, Is.SameAs(Mesh));
            Assert.That(contact.GetComponent<MeshFilter>(), Is.Null);
            Assert.That(contact.GetComponent<MeshRenderer>(), Is.Null);
        }

        bool Hit(float x, float z) => liquid.Raycast(new Ray(new Vector3(x, 2, z), Vector3.down), out _, 4);

        void AssertFootprint(float expectedArea)
        {
            Assert.That(area.GeometryError, Is.Null);
            Assert.That(liquid.sharedMesh, Is.SameAs(Mesh));
            Assert.That(Mesh.HasPreBakeCollisionMesh(liquid.convex), Is.True);
            var vertices = Mesh.vertices;
            var triangles = Mesh.triangles;
            float sum = 0;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = vertices[triangles[i]];
                var b = vertices[triangles[i + 1]];
                var c = vertices[triangles[i + 2]];
                var normal = Vector3.Cross(b - a, c - a);
                Assert.That(normal.y, Is.Positive);
                sum += normal.y * .5f;
            }
            Assert.That(sum, Is.EqualTo(expectedArea).Within(.0001f));
        }
    }
}

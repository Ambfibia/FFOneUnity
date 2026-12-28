using System.IO;
using System.Linq;
using FFOne.Editor;
using FFOne.World;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace FFOne.Tests
{
    public sealed class WorldContentTests
    {
        [Test]
        public void WorldCameraRetainsCrossingTerrainWithoutAdmittingDistantObjects()
        {
            var owner = new GameObject("world projection test");
            try
            {
                var camera = owner.AddComponent<Camera>();
                camera.nearClipPlane = .1f; camera.farClipPlane = 340;
                camera.fieldOfView = 45; camera.aspect = 16f / 9;
                WorldCameraProjection.Apply(camera);
                var clip = camera.projectionMatrix * new Vector4(0, 0, -700, 1);
                Assert.That(clip.z / clip.w, Is.LessThan(1), "Admitted terrain must not be sliced at far=340");
                var planes = GeometryUtility.CalculateFrustumPlanes(camera.cullingMatrix);
                Assert.That(GeometryUtility.TestPlanesAABB(planes, new Bounds(new Vector3(0, 0, 330), Vector3.one * 40)), Is.True);
                Assert.That(GeometryUtility.TestPlanesAABB(planes, new Bounds(new Vector3(0, 0, 700), Vector3.one * 40)), Is.False);
                Assert.That(camera.farClipPlane, Is.EqualTo(340));
            }
            finally { Object.DestroyImmediate(owner); }
        }

        [Test]
        public void BlendedWorldMaterialWritesRgbUsingUnityChannelBits()
        {
            string path = AssetDatabase.GUIDToAssetPath("8885435c53091454b98c3e1bc24d59a9");
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            var rgb = UnityEngine.Rendering.ColorWriteMask.Red | UnityEngine.Rendering.ColorWriteMask.Green |
                      UnityEngine.Rendering.ColorWriteMask.Blue;
            Assert.That(WorldMaterialState.UnityColorMask(7), Is.EqualTo((int)rgb));
            Assert.That((int)material.GetFloat("_ColorMask"), Is.EqualTo((int)rgb));
        }

        // This is a source-contract check: the tutorial may select a world-owned
        // dong, but that does not remove that dong from the main-world registry.
        [Test]
        public void WorldCatalogHasUniqueTilesAndMatchingAtmospheres()
        {
            var catalog = FFOne.Content.ContentAssets.Load<WorldCatalog>("World/Catalog");
            Assert.That(catalog, Is.Not.Null);
            var ids = catalog.Tiles.Select(tile => tile.Id).ToArray();
            Assert.That(ids, Is.Unique);
            Assert.That(ids, Does.Contain("map_01_01"));
            Assert.That(catalog.Atmospheres.Length, Is.EqualTo(ids.Length));
        }

        [Test]
        public void NativeGridPreservesPrecisionShiftsAndFrontFaceCollision()
        {
            // This cell has horizontal shifts. A Terrain height field alone would lose them.
            var prefab = FFOne.Content.ContentAssets.Load<GameObject>("World/Tiles/map_02_04/Terrain");
            var mesh = prefab.GetComponent<MeshFilter>().sharedMesh;
            Assert.That(prefab.GetComponent<MeshCollider>().sharedMesh, Is.SameAs(mesh));
            Assert.That(mesh.vertexCount, Is.EqualTo(16641));
            Assert.That(mesh.triangles.Length, Is.EqualTo(98304));
            Assert.That(mesh.triangles.Take(3), Is.EqualTo(new[] { 0, 129, 1 }));
            Assert.That(mesh.normals.Length, Is.EqualTo(mesh.vertexCount));
            Assert.That(mesh.colors.Length, Is.EqualTo(mesh.vertexCount));

            var vertices = mesh.vertices;
            Assert.That(vertices[128].x, Is.EqualTo(512));
            Assert.That(vertices[128 * 129].z, Is.EqualTo(512));
            var heights = TutorialHeightmap.Read(File.ReadAllBytes(
                EnvironmentWorldWorkspace.Folder("map_02_04") + "/Textures/Heightmap.png"), 129);
            for (int row = 0; row < 129; row++)
                for (int column = 0; column < 129; column++)
                    Assert.That(vertices[129 * row + column].y, Is.EqualTo(heights[row, column] * 600).Within(.0001));

            int shifted = 2 * 129 + 33;
            Assert.That(vertices[shifted].x, Is.EqualTo(132));
            Assert.That(vertices[shifted].z, Is.EqualTo(12));
            Assert.That(mesh.uv[shifted], Is.EqualTo(new Vector2(33f / 128, 1 - 2.5f / 128)));
            var root = new GameObject("terrain collision fixture");
            try
            {
                var collider = root.AddComponent<MeshCollider>();
                collider.sharedMesh = mesh;
                Physics.SyncTransforms();
                var expected = (vertices[0] + vertices[129] + vertices[1]) / 3;
                var ray = new Ray(expected + Vector3.up * 10, Vector3.down);
                Assert.That(collider.Raycast(ray, out var hit, 20), Is.True);
                Assert.That(hit.point.y, Is.EqualTo(expected.y).Within(.001));
                Assert.That(hit.normal.y, Is.GreaterThan(.9f));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void NativeRootChainComposesRotationScaleAndMirroredTranslation()
        {
            var instance = JObject.Parse("{\"transform\":{\"translation\":[2,5,7],\"rotation\":[0,0,0,1],\"scale\":[1,1,1]}," +
                "\"rootChain\":{\"nodes\":[{\"nativeLocalTransform\":{\"translation\":[-512,0,512],\"rotation\":[0,-0.7071067812,0,0.7071067812],\"scale\":[2,2,2]}}]}}");
            var root = new GameObject("terrain root chain fixture");
            try
            {
                Matrix4x4 TransformOf(JToken trs) => Matrix4x4.TRS(WorldBehaviour.NativeVector(trs["translation"]),
                    WorldBehaviour.NativeRotation(trs["rotation"]), WorldBehaviour.Vector(trs["scale"]));
                var matrix = TransformOf(instance["transform"]);
                foreach (var node in instance["rootChain"]["nodes"])
                    matrix = TransformOf(node["nativeLocalTransform"]) * matrix;
                WorldBehaviour.SetMatrix(root.transform, matrix);
                Assert.That(Vector3.Distance(root.transform.position, new Vector3(526, 10, 516)), Is.LessThan(.001));
                Assert.That(Vector3.Distance(root.transform.forward, Vector3.right), Is.LessThan(.00001));
                Assert.That(Vector3.Distance(root.transform.localScale, Vector3.one * 2), Is.LessThan(.00001));
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void NativeLightmapRetainsMipLevelsSamplerAndGammaInterpolation()
        {
            const string guid = "f0d01dddcea3c704abb4ef55fc356260";
            string path = AssetDatabase.GUIDToAssetPath(guid);
            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            Assert.That(texture.width, Is.EqualTo(1024));
            Assert.That(texture.height, Is.EqualTo(1024));
            Assert.That(texture.mipmapCount, Is.EqualTo(11));
            Assert.That(texture.filterMode, Is.EqualTo(FilterMode.Bilinear));
            Assert.That(texture.wrapMode, Is.EqualTo(TextureWrapMode.Clamp));
            Assert.That(texture.mipMapBias, Is.EqualTo(0));
            Assert.That(GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat), Is.False,
                "Native terrain lightmap interpolates gamma-encoded bytes before final framebuffer conversion.");
            Assert.That(AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(texture)), Is.EqualTo(guid));
        }
    }
}

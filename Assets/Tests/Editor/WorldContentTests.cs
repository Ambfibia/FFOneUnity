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

        [Test]
        public void SceneStreamerUsesOnlyCoordinateAddresses()
        {
            Assert.IsFalse(File.Exists("Assets/World/WorldStreamer.prefab"));
            var fields = typeof(WorldStreamer).GetFields();
            Assert.IsFalse(fields.Any(field => field.Name is "Tiles" or "NeighborWater" or "FutureSky" or
                "PastSky" or "WindLeaves" or "InfectedSpores"));
            var cells = WorldTileReference.All();
            var ids = cells.Select(tile => tile.Id).ToArray();
            Assert.That(ids, Is.Unique);
            Assert.That(ids, Does.Contain("map_01_01"));
            Assert.That(cells.Select(tile => tile.SceneAddress), Is.Unique);
        }

        [Test]
        public void NativeTerrainPreservesTheAcceptedHeightGrid()
        {
            EnvironmentCellBinding.Read("map_02_04", scene =>
            {
                var terrain = NativeWorldColliderTests.AssertTerrain(scene);
                Assert.False(PrefabUtility.IsPartOfPrefabInstance(terrain));
                var data = terrain.terrainData;
                Assert.AreEqual(513, data.heightmapResolution);
                var heights = data.GetHeights(0, 0, 513, 513);
                // The original survey grid has a sample every four metres.
                // Hash Unity's decoded heights. Raw serialized samples can round one unit lower.
                using var buffer = new MemoryStream();
                using var writer = new BinaryWriter(buffer);
                for (int z = 0; z <= 512; z += 4)
                    for (int x = 0; x <= 512; x += 4)
                        writer.Write((ushort)Mathf.RoundToInt(heights[z, x] * 32767));
                using var hash = System.Security.Cryptography.SHA256.Create();
                Assert.AreEqual("cbef122605763ad644c7ec6e41cf83fa484da8b8d84346bb416ed3a828379d5b",
                    System.BitConverter.ToString(hash.ComputeHash(buffer.ToArray())).Replace("-", "").ToLowerInvariant());
                return true;
            });
        }

        [Test]
        public void NativeTerrainSamplesTheSurfaceAcrossShiftedRows()
        {
            EnvironmentCellBinding.Read("map_02_04", scene =>
            {
                var terrain = scene.RequireTerrain(out var collider);
                var data = terrain.terrainData;
                Assert.AreSame(data, collider.terrainData);
                // This point lay between the displaced survey rows at z=4 and z=12.
                var expected = new Vector3(1024 + 132, -300 + 249.73601f, 2048 + 8);
                var ray = new Ray(expected + Vector3.up * 10, Vector3.down);
                Assert.True(collider.Raycast(ray, out var hit, 20));
                Assert.That(hit.point.y, Is.EqualTo(expected.y).Within(data.size.y / 32767f));
                Assert.Greater(hit.normal.y, .9f);
                return true;
            });
        }

        [Test]
        public void NativeRootChainComposesRotationScaleAndMirroredTranslation()
        {
            var instance = JObject.Parse("{\"transform\":{\"translation\":[2,5,7],\"rotation\":[0,0,0,1],\"scale\":[1,1,1]}," +
                "\"rootChain\":{\"nodes\":[{\"nativeLocalTransform\":{\"translation\":[-512,0,512],\"rotation\":[0,-0.7071067812,0,0.7071067812],\"scale\":[2,2,2]}}]}}");
            var root = new GameObject("terrain root chain fixture");
            try
            {
                Matrix4x4 TransformOf(JToken trs) => Matrix4x4.TRS(WorldMotionPublication.NativeVector(trs["translation"]),
                    WorldMotionPublication.NativeRotation(trs["rotation"]), WorldMotionPublication.Vector(trs["scale"]));
                var matrix = TransformOf(instance["transform"]);
                foreach (var node in instance["rootChain"]["nodes"])
                    matrix = TransformOf(node["nativeLocalTransform"]) * matrix;
                WorldMotionPublication.SetMatrix(root.transform, matrix);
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

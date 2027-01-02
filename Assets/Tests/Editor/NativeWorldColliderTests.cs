using System.Linq;
using System.Reflection;
using FFOne.Editor;
using FFOne.World;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace FFOne.Tests
{
    public sealed class NativeWorldColliderTests
    {
        internal static Terrain AssertTerrain(Scene scene)
        {
            var terrain = scene.RequireTerrain(out var ground);
            Assert.AreSame(terrain.terrainData, ground.terrainData, scene.name);
            var components = new[] { typeof(Transform), typeof(Terrain), typeof(TerrainCollider) };
            if (scene.name is "map_00_01" or "map_01_01" or "map_02_01")
                components = components.Append(typeof(Tutorial.TutorialScenery)).ToArray();
            Assert.That(terrain.GetComponents<Component>().Select(c => c ? c.GetType() : null), Is.EquivalentTo(components), scene.name);
            Assert.True(AssetDatabase.Contains(terrain.terrainData), scene.name);
            Assert.True(terrain.drawHeightmap, scene.name);
            Assert.IsNotEmpty(terrain.terrainData.terrainLayers, scene.name);
            Assert.True(terrain.terrainData.terrainLayers.All(layer => layer && layer.diffuseTexture), scene.name);
            Assert.AreEqual(new Vector3(512, 600, 512), terrain.terrainData.size, scene.name);
            Assert.GreaterOrEqual(terrain.terrainData.heightmapResolution, 513, scene.name);
            return terrain;
        }

        // Preview scenes isolate editor objects. Copy the actual authored collider
        // geometry and transforms into the physics scene used by the controller.
        static Collider CopyCollider(Collider source, Transform parent)
        {
            var host = new GameObject(source.name);
            host.transform.SetParent(parent, false);
            host.transform.SetPositionAndRotation(source.transform.position, source.transform.rotation);
            host.transform.localScale = source.transform.lossyScale;
            var copy = (Collider)host.AddComponent(source.GetType());
            EditorUtility.CopySerialized(source, copy);
            return copy;
        }

        [TestCase("map_08_07", 187, 211, 157, 211, 123, 221, 99, 221)]
        [TestCase("map_08_07", 321, 79, 329, 79, 277, 89, 303, 89, 447, 79, 449, 89, 505, 89)]
        [TestCase("map_09_08", 121, 409, 135, 409)]
        [TestCase("map_07_07", 403, 131, 413, 131, 403, 129, 413, 129, 385, 143, 423, 143)]
        [TestCase("map_07_06", 183, 393, 183, 473)]
        [TestCase("map_12_01", 403, 339, 457, 243)]
        public void SidewalkContinuesPastStreetFurnitureAndDriveways(string tile, params int[] coordinates)
        {
            EnvironmentCellBinding.Read(tile, scene =>
            {
                var terrain = scene.RequireTerrain(out _);
                var data = terrain.terrainData;
                var mask = new GroundControl.PaintCell[data.alphamapWidth * data.alphamapHeight];
                GroundControl.WriteRoadEdges(data, data.terrainLayers, mask);
                var sections = scene.GetComponentsInChildren<MeshCollider>()
                    .Where(c => c.sharedMesh && c.sharedMesh.name == "Sidewalk").ToArray();
                for (int i = 0; i < coordinates.Length; i += 2)
                {
                    int column = Mathf.FloorToInt(coordinates[i] * data.alphamapWidth / data.size.x);
                    int row = Mathf.FloorToInt(coordinates[i + 1] * data.alphamapHeight / data.size.z);
                    Assert.AreEqual(GroundControl.Paved, mask[row * data.alphamapWidth + column].Surface,
                        "Coarse terrain must show paving where it intersects the sidewalk.");
                    var point = terrain.GetPosition() + new Vector3(coordinates[i], 0, coordinates[i + 1]);
                    point.y += terrain.SampleHeight(point);
                    var ray = new Ray(point + Vector3.up, Vector3.down);
                    var section = sections.Single(c => c.Raycast(ray, out _, 2));
                    Assert.AreSame(section.sharedMesh, section.GetComponent<MeshFilter>().sharedMesh);
                    Assert.True(section.Raycast(ray, out var hit, 2));
                    Assert.That(hit.point.y - point.y, Is.InRange(.001f, .3f), point.ToString());
                }
                return true;
            });
        }

        [TestCase("map_09_07", 123, 319, 3, false)]
        [TestCase("map_08_07", 265, 89, 3, true)]
        [TestCase("map_08_07", 123, 89, 4, true)]
        public void SideRoadStaysOpenAcrossTheKerb(string tile, int x, int z, int lanes, bool north)
        {
            EnvironmentCellBinding.Read(tile, scene =>
            {
                var terrain = scene.RequireTerrain(out _);
                var data = terrain.terrainData;
                var mask = new GroundControl.PaintCell[data.alphamapWidth * data.alphamapHeight];
                GroundControl.WriteRoadEdges(data, data.terrainLayers, mask);
                var sections = scene.GetComponentsInChildren<MeshCollider>()
                    .Where(c => c.sharedMesh && c.sharedMesh.name == "Sidewalk").ToArray();
                for (int i = 0; i < lanes; i++)
                {
                    int px = x + (north ? 2 * i : 0);
                    int pz = z + (north ? 0 : 2 * i);
                    var cell = mask[pz / 2 * data.alphamapWidth + px / 2];
                    Assert.AreEqual(GroundControl.HardGround, cell.Surface);
                    var point = terrain.GetPosition() + new Vector3(px, 0, pz);
                    point.y += terrain.SampleHeight(point);
                    var ray = new Ray(point + Vector3.up, Vector3.down);
                    Assert.False(sections.Any(c => c.Raycast(ray, out _, 2)), point.ToString());
                }
                return true;
            });
        }

        [TestCase("map_12_01", 184, 147)]
        [TestCase("map_07_06", 184, 393)]
        [TestCase("map_06_06", 220, 283)]
        [TestCase("map_04_04", 256, 257)]
        public void SidewalkHasAStandingEdgeAndCanBeCrossedWithoutJumping(string tile, int x, int z)
        {
            EnvironmentCellBinding.Read(tile, scene =>
            {
                var terrain = scene.RequireTerrain(out var ground);
                var edge = terrain.GetPosition() + new Vector3(x, 0, z);
                edge.y += terrain.SampleHeight(edge);
                var ray = new Ray(edge + Vector3.up + Vector3.left * .05f, Vector3.down);
                var pavement = scene.GetComponentsInChildren<MeshCollider>()
                    .Single(c => c.sharedMesh && c.sharedMesh.name == "Sidewalk" && c.Raycast(ray, out _, 2));
                Assert.True(pavement.Raycast(ray, out var top, 2));
                float step = top.point.y - edge.y;
                Assert.That(step, Is.InRange(.05f, .3f), tile);
                var fromRoad = new Ray(edge + Vector3.right * .5f + Vector3.up * (step * .5f), Vector3.left);
                Assert.True(pavement.Raycast(fromRoad, out var face, 1));
                Assert.That(face.normal.x, Is.GreaterThan(.99f), "The kerb must face the road.");

                var root = new GameObject("Sidewalk crossing");
                try
                {
                    CopyCollider(ground, root.transform);
                    CopyCollider(pavement, root.transform);
                    var player = new GameObject("Pedestrian");
                    player.transform.SetParent(root.transform, false);
                    player.transform.position = edge + Vector3.right + Vector3.up * .04f;
                    var motor = player.AddComponent<CharacterController>();
                    NativePlayerMotor.Configure(motor);
                    Physics.SyncTransforms();
                    float vertical = 0, age = 0;
                    foreach (int direction in new[] { -1, 1 })
                    {
                        for (int frame = 0; frame < 30; frame++)
                            NativePlayerMotor.Step(motor, Vector3.right * (direction * 4), ref vertical, ref age, 1f / 60, false, false);
                        Assert.That((player.transform.position.x - edge.x) * direction, Is.GreaterThan(.6f), tile);
                        Assert.True(NativePlayerMotor.IsGrounded(motor, vertical), tile);
                    }
                }
                finally { Object.DestroyImmediate(root); }
                return true;
            });
        }

        [Test]
        public void OriginalPlayerCapsulePassesTheTutorialJumpRoute()
        {
            EnvironmentCellBinding.Read("map_01_01", scene =>
            {
                var terrain = AssertTerrain(scene);
                var root = new GameObject("tutorial route collision regression");
                try
                {
                    foreach (var collider in scene.GetComponentsInChildren<Collider>(true))
                        if (collider.enabled && !collider.isTrigger)
                            CopyCollider(collider, root.transform);
                    Assert.AreSame(terrain.terrainData, root.GetComponentsInChildren<TerrainCollider>().Single().terrainData);
                    Physics.SyncTransforms();
                    var player = new GameObject("original OwnUser capsule"); player.transform.SetParent(root.transform, false);
                    player.transform.position = new Vector3(555.82f, -105, 654.2f);
                    var motor = player.AddComponent<CharacterController>(); NativePlayerMotor.Configure(motor);
                    var destination = new Vector3(566, -99, 665);
                    float vertical = 0; int jumps = 0;
                    // Walk and jump over the original rocks; no ground snaps or warps.
                    for (int tick = 0; tick < 800; tick++)
                    {
                        var direction = Vector3.ProjectOnPlane(destination - player.transform.position, Vector3.up);
                        if (motor.isGrounded && vertical <= 0 && direction.magnitude > .15f)
                        { vertical = 5.68f; jumps++; }
                        else vertical = Mathf.Max(-10, vertical - 10 / 60f);
                        motor.Move((direction.magnitude > .15f ? direction.normalized * .1f : Vector3.zero) + Vector3.up * (vertical / 60f) - Vector3.one * .000001f);
                        if (motor.isGrounded && Vector3.Distance(player.transform.position, destination) < 3) break;
                    }
                    Assert.That(jumps, Is.GreaterThan(0));
                    Assert.That(motor.isGrounded, Is.True, "The jump lesson requires landing before progressing.");
                    Assert.That(Vector3.Distance(player.transform.position, destination), Is.LessThan(3), "The original jump marker must be reachable using the production capsule and authored meshes.");
                }
                finally { Object.DestroyImmediate(root); }
                return true;
            });
        }

        [Test]
        public void OriginalPlayerCapsuleFitsANativeWidthPassage()
        {
            var root = new GameObject("native passage regression");
            try
            {
                foreach (float x in new[] { -.85f, .85f })
                {
                    var wall = new GameObject("wall"); wall.transform.SetParent(root.transform, false);
                    wall.transform.position = new Vector3(x, 1, 0);
                    wall.AddComponent<BoxCollider>().size = new Vector3(1, 2, 8);
                }
                var player = new GameObject("OwnUser"); player.transform.SetParent(root.transform, false);
                player.transform.position = new Vector3(0, 0, -3);
                var motor = player.AddComponent<CharacterController>(); NativePlayerMotor.Configure(motor);
                Physics.SyncTransforms();
                for (int tick = 0; tick < 120; tick++) motor.Move(Vector3.forward * .05f);
                Assert.That(player.transform.position.z, Is.GreaterThan(2.9f), "A 0.7 m passage admits the original 0.6 m capsule.");
            }
            finally { Object.DestroyImmediate(root); }
        }

        static MeshCollider MeshAt(Scene scene, Vector3 position, int vertices, int indices, int layer = -1)
        {
            var collider = scene.GetComponentsInChildren<MeshCollider>(true).Single(c =>
                (layer < 0 || c.gameObject.layer == layer) && Vector3.Distance(c.transform.position, position) < .001f);
            Assert.True(collider.enabled && !collider.isTrigger);
            var mesh = collider.sharedMesh;
            Assert.IsNotNull(mesh);
            Assert.AreEqual(vertices, mesh.vertexCount);
            Assert.AreEqual(1, mesh.subMeshCount);
            Assert.AreEqual(MeshTopology.Triangles, mesh.GetTopology(0));
            Assert.AreEqual(indices, mesh.GetIndexCount(0));
            return collider;
        }

        [TestCase(907f, 685f)]
        [TestCase(908f, 682f)]
        public void PublishedTutorialBridgeHasAnUpwardSupportingFace(float x, float z)
        {
            EnvironmentCellBinding.Read("map_01_01", scene =>
            {
                var bridge = MeshAt(scene, new Vector3(906.1095f, 10.809731f, 710.74963f), 44, 78).sharedMesh;
                var placements = scene.GetComponentsInChildren<MeshCollider>(true)
                    .Where(c => c.sharedMesh == bridge && c.enabled && !c.isTrigger).ToArray();
                Assert.That(placements.Length, Is.GreaterThanOrEqualTo(7));
                bool supported = false;
                var root = new GameObject("authored bridge collision regression");
                try
                {
                    foreach (var placement in placements)
                    {
                        var collider = CopyCollider(placement, root.transform);
                        Physics.SyncTransforms();
                        if (!collider.Raycast(new Ray(new Vector3(x, 14, z), Vector3.down), out var hit, 4)) continue;
                        Assert.That(hit.normal.y, Is.GreaterThan(.9f));
                        Assert.That(hit.point.y, Is.InRange(11f, 11.2f));
                        supported = true;
                    }
                    Assert.That(supported, Is.True, "The authored NPC spawn must hit the front face of the bridge floor.");
                }
                finally { Object.DestroyImmediate(root); }
                return true;
            });
        }

        [TestCase(SurfaceInfection.FusionMatterLayer, 2538, 10167)]
        [TestCase(SurfaceInfection.WaterLayer, 25, 45)]
        public void TutorialWaterRetainsAnUpwardFrontFace(int layer, int vertexCount, int indexCount)
        {
            EnvironmentCellBinding.Read("map_01_01", scene =>
            {
                var source = MeshAt(scene, new Vector3(512, 0, 512), vertexCount, indexCount, layer);
                var mesh = source.sharedMesh;
                var vertices = mesh.vertices;
                var indices = mesh.triangles;
                int triangle = Enumerable.Range(0, indices.Length / 3).First(i =>
                    Mathf.Abs(Vector3.Cross(vertices[indices[i * 3 + 1]] - vertices[indices[i * 3]],
                        vertices[indices[i * 3 + 2]] - vertices[indices[i * 3]]).y) > .1f) * 3;
                var point = (vertices[indices[triangle]] + vertices[indices[triangle + 1]] + vertices[indices[triangle + 2]]) / 3;
                var host = new GameObject("tutorial water collision regression");
                try
                {
                    var collider = CopyCollider(source, host.transform);
                    Physics.SyncTransforms();
                    point = collider.transform.TransformPoint(point);
                    Assert.That(collider.Raycast(new Ray(point + Vector3.up * 10, Vector3.down), out var hit, 20), Is.True);
                    Assert.That(hit.normal.y, Is.GreaterThan(.5f));
                }
                finally { Object.DestroyImmediate(host); }
                return true;
            });
        }

        [Test]
        public void StreamingWaitsForInitializationBeforeUsingItsDependencies()
        {
            var host = new GameObject("stream initialization regression");
            try
            {
                var stream = host.AddComponent<WorldStreamer>();
                Assert.DoesNotThrow(() => typeof(WorldStreamer).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(stream, null));
                Assert.That(stream.IsReady, Is.False);
            }
            finally { Object.DestroyImmediate(host); }
        }
    }
}
